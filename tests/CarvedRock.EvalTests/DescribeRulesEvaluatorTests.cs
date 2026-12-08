using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace CarvedRock.EvalTests;

// An evaluator is code, so it gets tests like any other code: known good and bad strings in, expected
// verdicts out. Fast and free (no app, no real model), so these run in a normal test run. They are the
// reason a failing rule in the eval report can be trusted to be about the description, not the checker.
//
// The factual tone rule asks a model. Here the "model" is a fake chat client that returns a canned reply,
// so the evaluator's own logic (how it reads the verdict) is tested without a call. Whether the real
// judge's verdicts are any good is a different question, and not one a unit test can answer.
public class DescribeRulesEvaluatorTests
{
    private static readonly string[] SleepingBagFeatures = ["Compact", "Rated for 0°F", "Water-resistant down insulation"];

    // The judge's reply, as JSON. Factual by default, so the code-rule tests are not about tone.
    private const string Factual = """{"isFactual": true, "reason": "Plain statements of fact."}""";

    private static async Task<EvaluationResult> EvaluateAsync(string description, string name,
        string[] features, string judgeReply = Factual)
    {
        var evaluator = new DescribeRulesEvaluator();
        return await evaluator.EvaluateAsync([], new ChatResponse(new ChatMessage(ChatRole.Assistant, description)),
            new ChatConfiguration(new FakeChatClient(judgeReply)),
            [new DescribeInputContext(name, features)]);
    }

    private static Task<EvaluationResult> EvaluateAsync(string description, string name, params string[] features) =>
        EvaluateAsync(description, name, features, Factual);

    private static bool Passed(EvaluationResult result, string rule) => result.Get<BooleanMetric>(rule).Value == true;

    // Answers every request with the same text and records nothing else.
    private sealed class FakeChatClient(string reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Test]
    public async Task ACleanDescriptionPassesEveryRule()
    {
        var result = await EvaluateAsync("Compact down bag rated for 0°F, with water-resistant insulation.",
            "Trailblazer Sleeping Bag", SleepingBagFeatures);

        foreach (var rule in DescribeRulesEvaluator.RuleNames)
            await Assert.That(Passed(result, rule)).IsTrue().Because($"{rule}: {result.Get<BooleanMetric>(rule).Reason}");
    }

    [Test]
    public async Task ANotFactualVerdictFailsTheToneRuleWithTheJudgesReason()
    {
        var result = await EvaluateAsync("Boots with unrivaled traction.", "Trail Boots", ["Grippy sole"],
            """{"isFactual": false, "reason": "'unrivaled traction' is a promotional claim."}""");

        var tone = result.Get<BooleanMetric>(DescribeRulesEvaluator.FactualTone);
        await Assert.That(tone.Value).IsFalse();
        await Assert.That(tone.Reason).Contains("unrivaled traction");
        await Assert.That(tone.Interpretation!.Failed).IsTrue();
    }

    [Test]
    public async Task AReplyThatIsNotAVerdictGivesNoScoreInsteadOfAPass()
    {
        var result = await EvaluateAsync("Warm and compact.", "Bag", ["Warm"], "I think it is fine.");

        var tone = result.Get<BooleanMetric>(DescribeRulesEvaluator.FactualTone);
        await Assert.That(tone.Value).IsNull();   // the eval test treats "no verdict" as a failure
    }

    [Test]
    public async Task WithoutAChatConfigurationTheEvaluatorSaysSo()
    {
        var evaluator = new DescribeRulesEvaluator();

        await Assert.That(async () => await evaluator.EvaluateAsync([],
                new ChatResponse(new ChatMessage(ChatRole.Assistant, "Warm.")),
                additionalContext: [new DescribeInputContext("Bag", ["Warm"])]))
            .Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("The Trailblazer Sleeping Bag keeps you warm.", true)]
    [Arguments("the TRAILBLAZER SLEEPING BAG keeps you warm.", true)]   // case does not matter
    [Arguments("A warm sleeping bag for cold nights.", false)]          // only part of the name: fine
    public async Task NameRule(string description, bool nameRepeated)
    {
        var result = await EvaluateAsync(description, "Trailblazer Sleeping Bag", SleepingBagFeatures);

        await Assert.That(Passed(result, DescribeRulesEvaluator.NameNotRepeated)).IsEqualTo(!nameRepeated);
    }

    [Test]
    [Arguments("**Warm** and compact.", false)]
    [Arguments("A \"warm\" bag.", false)]
    [Arguments("Warm and compact 🔥", false)]
    [Arguments("Rated for 0°F, kid's size.", true)]   // a degree sign and an apostrophe are plain text
    public async Task PlainTextRule(string description, bool expected)
    {
        var result = await EvaluateAsync(description, "Bag", "Warm", "Rated for 0°F");

        await Assert.That(Passed(result, DescribeRulesEvaluator.PlainText)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("The best bag for winter.", false)]
    [Arguments("An ultimate camping companion.", false)]
    [Arguments("Rated for the bestial cold.", true)]   // whole words only
    [Arguments("Warm and compact.", true)]
    public async Task SuperlativeRule(string description, bool expected)
    {
        var result = await EvaluateAsync(description, "Bag", "Warm");

        await Assert.That(Passed(result, DescribeRulesEvaluator.NoSuperlatives)).IsEqualTo(expected);
    }

    [Test]
    public async Task LimitRuleAcceptsTheLimitAndRejectsOneMore()
    {
        var atLimit = await EvaluateAsync(new string('a', CarvedRock.Core.ProductLimits.MaxDescriptionLength), "Bag", "Warm");
        var over = await EvaluateAsync(new string('a', CarvedRock.Core.ProductLimits.MaxDescriptionLength + 1), "Bag", "Warm");
        var empty = await EvaluateAsync("  ", "Bag", "Warm");

        await Assert.That(Passed(atLimit, DescribeRulesEvaluator.WithinLimit)).IsTrue();
        await Assert.That(Passed(over, DescribeRulesEvaluator.WithinLimit)).IsFalse();
        await Assert.That(Passed(empty, DescribeRulesEvaluator.WithinLimit)).IsFalse();
    }

    [Test]
    public async Task EveryFailureSaysWhy()
    {
        var result = await EvaluateAsync("The best Bag ever.", "Bag", "Warm");

        foreach (var rule in new[] { DescribeRulesEvaluator.NameNotRepeated, DescribeRulesEvaluator.NoSuperlatives })
        {
            var metric = result.Get<BooleanMetric>(rule);
            await Assert.That(metric.Value).IsFalse();
            await Assert.That(metric.Reason).IsNotNullOrWhiteSpace();
            await Assert.That(metric.Interpretation!.Failed).IsTrue();
        }
    }
}
