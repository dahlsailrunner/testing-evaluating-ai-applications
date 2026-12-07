using System.Text.RegularExpressions;
using CarvedRock.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace CarvedRock.EvalTests.Utils;

// The product details a description was written from. An evaluator only sees the
// messages and the response, so anything else it needs travels as an 
// EvaluationContext (the built-in evaluators do the same: 
// GroundednessEvaluatorContext, CompletenessEvaluatorContext). The constructors
// of the base class are protected, so a custom context has to be a subclass.
public sealed class DescribeInputContext(string name, IReadOnlyList<string> keyFeatures)
    : EvaluationContext("Product details", new TextContent(Render(name, keyFeatures)))
{
    public string ProductName { get; } = name;
    public IReadOnlyList<string> KeyFeatures { get; } = keyFeatures;
    public string Rendered { get; } = Render(name, keyFeatures);

    // Also the text the groundedness judge checks the description against.
    public static string Render(string name, IReadOnlyList<string> keyFeatures) =>
        $"Product name: {name}\nKey features:\n{string.Join("\n", keyFeatures.Select(f => $"- {f}"))}";
}

// A custom evaluator: CarvedRock's house rules for a product description, as code.
//
// Most of these rules have a right answer a program can check: free, instant, and
// the same result every time for the same text. Those are code. One (factual
// tone) is a matter of meaning, so it asks a model, and an evaluator is free to
// do that: it is handed the judge's chat client. Put everything checkable in 
// code, and spend a model call only where code cannot decide.
//
// One BooleanMetric per rule, each with a reason, so the report says WHICH rule failed and why.
public class DescribeRulesEvaluator : IEvaluator
{
    public const string NameNotRepeated = "Name Not Repeated";
    public const string PlainText = "Plain Text";
    public const string NoSuperlatives = "No Superlatives";
    public const string WithinLimit = "Within Limit";
    public const string FactualTone = "Factual Tone";   // the model-judged one

    // Every rule this evaluator reports: four are plain code, the last one asks a model.
    public static readonly string[] RuleNames = [NameNotRepeated, PlainText, NoSuperlatives, WithinLimit, FactualTone];

    public IReadOnlyCollection<string> EvaluationMetricNames => RuleNames;

    private static readonly string[] Superlatives =
        ["best", "ultimate", "finest", "greatest", "perfect", "unbeatable", "unmatched", "unrivaled", "world-class"];

    public async ValueTask<EvaluationResult> EvaluateAsync(
        IEnumerable<ChatMessage> messages,
        ChatResponse modelResponse,
        ChatConfiguration? chatConfiguration = null,
        IEnumerable<EvaluationContext>? additionalContext = null,
        CancellationToken cancellationToken = default)
    {
        var input = additionalContext?.OfType<DescribeInputContext>().SingleOrDefault()
                    ?? throw new InvalidOperationException(
                        $"{nameof(DescribeRulesEvaluator)} needs a {nameof(DescribeInputContext)}.");
        var description = modelResponse.Text.Trim();

        // Like the built-in evaluators, this needs the judge's chat client; the reporting
        // configuration always supplies one.
        if (chatConfiguration is null)
            throw new InvalidOperationException($"{nameof(DescribeRulesEvaluator)} needs a ChatConfiguration.");

        return new EvaluationResult(
            NameIsNotRepeated(description, input.ProductName),
            IsPlainText(description),
            HasNoSuperlatives(description),
            IsWithinLimit(description),
            await IsFactualInToneAsync(description, chatConfiguration, cancellationToken));
    }

    // The name is shown right next to the description, so repeating it 
    // astes the few characters we have. Only the whole name counts; "Trail" 
    // or "Boots" on their own are ordinary words.
    private static BooleanMetric NameIsNotRepeated(string description, string name)
    {
        var at = description.IndexOf(name.Trim(), StringComparison.OrdinalIgnoreCase);
        return Metric(NameNotRepeated, at < 0,
            "The description does not contain the product name.",
            $"The description contains the product name '{name}' (at position {at}).");
    }

    private static BooleanMetric IsPlainText(string description)
    {
        var problems = new List<string>();
        if (description.IndexOfAny(['*', '#', '`', '_', '[', ']']) >= 0) problems.Add("markdown characters");
        if (description.IndexOfAny(['"', '“', '”']) >= 0) problems.Add("quotation marks");
        if (description.Any(IsEmojiPart)) problems.Add("an emoji");
        return Metric(PlainText, problems.Count == 0,
            "Plain text: no markdown, quotation marks or emoji.",
            $"The description contains {string.Join(" and ", problems)}.");
    }

    // Degree signs and the like are fine; this only looks for emoji and their building blocks.
    private static bool IsEmojiPart(char c) =>
        char.IsSurrogate(c) || c == '️' || (c >= '☀' && c <= '➿') || (c >= '⬀' && c <= '⯿');

    private static BooleanMetric HasNoSuperlatives(string description)
    {
        var found = Superlatives
            .Where(w => Regex.IsMatch(description, $@"\b{Regex.Escape(w)}\b", RegexOptions.IgnoreCase))
            .ToList();
        return Metric(NoSuperlatives, found.Count == 0,
            "No superlatives from the banned list.",
            $"The description uses: {string.Join(", ", found)}.");
    }

    // The one rule that needs a model. The word list above catches "best" 
    // and "ultimate" but not "unrivaled traction" or "the only boot you 
    // will ever need": what makes a claim promotional is meaning, not spelling. 
    // So the evaluator asks the judge model, through the ChatConfiguration the
    // reporting configuration hands to every evaluator. (Unsupported FACTS 
    // are the groundedness judge's job, so this one only looks at tone.)
    private record ToneVerdict(bool IsFactual, string Reason);

    private const string ToneInstructions =
        """
        You review product descriptions for an outdoor gear store whose house style is 
        factual. Decide whether the description is factual in tone. It is NOT factual
        if it makes comparative, promotional or absolute claims, such as being better
        than other products, having no equal, or being right for everyone, however
        it is worded. Plain statements of what the product is and does are factual, 
        even when enthusiastic. 
        
        Answer with isFactual and a one sentence reason that quotes the offending 
        words, if any.
        """;

    private static async Task<BooleanMetric> IsFactualInToneAsync(
        string description, ChatConfiguration chatConfiguration, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        var response = await chatConfiguration.ChatClient.GetResponseAsync<ToneVerdict>(
            [new ChatMessage(ChatRole.System, ToneInstructions),
             new ChatMessage(ChatRole.User, $"Description:\n{description}")],
            new ChatOptions { Temperature = 0 },   // steadier verdicts (the fixture drops this for models that reject it)
            cancellationToken: cancellationToken);

        var metric = response.TryGetResult(out var verdict)
            ? Metric(FactualTone, verdict.IsFactual, verdict.Reason, verdict.Reason)
            : new BooleanMetric(FactualTone, null, "The judge did not return a usable verdict.");

        // Adds the model name, token counts and duration, the same metadata
        // the built-in evaluators attach, so the report and the usage totals
        // count this judge too.
        metric.AddOrUpdateChatMetadata(response, DateTime.UtcNow - started);
        return metric;
    }

    // The same limit the API enforces (ProductLimits). The API reports a draft
    // over it as invalid and never trims it; here a draft over the limit is a failing
    // case, so the editor never has to cut.
    private static BooleanMetric IsWithinLimit(string description) =>
        Metric(WithinLimit, description.Length is > 0 and <= ProductLimits.MaxDescriptionLength,
            $"{description.Length} characters, within the limit of {ProductLimits.MaxDescriptionLength}.",
            description.Length == 0
                ? "The description is empty."
                : $"{description.Length} characters; the limit is {ProductLimits.MaxDescriptionLength}.");

    private static BooleanMetric Metric(string name, bool passed, string passReason, string failReason)
    {
        var metric = new BooleanMetric(name, passed, passed ? passReason : failReason);
        metric.Interpretation = passed
            ? new EvaluationMetricInterpretation(EvaluationRating.Good)
            : new EvaluationMetricInterpretation(EvaluationRating.Unacceptable, failed: true, reason: failReason);
        return metric;
    }
}
