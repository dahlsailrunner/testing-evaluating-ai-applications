using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace CarvedRock.EvalTests;

// Evaluating a generative feature: POST /agent/describe turns a name, a category and a few key features
// into a catalog description. No tools, no retrieval, and no single right answer, so there is no
// reference to compare with. Instead each description is checked two ways:
//   1. our own evaluator (DescribeRulesEvaluator): name not repeated, plain text, no superlatives and
//      within the length limit as code, plus factual tone, which asks a model
//   2. groundedness (the built-in model judge), against the key features the caller supplied; this is
//      also what catches an invented number or claim
// The prompt version rides along as a tag, so the AI evaluation report can put two prompts side by side.
[Category("Evals")]
[ClassDataSource<EvalFixture>(Shared = SharedType.PerTestSession)]
public class DescribeEvalTests(EvalFixture fixture)
{
    private static readonly DescribeDataset Dataset = DescribeDataset.Load();

    private static readonly double MinGroundedness = EvalFixture.Judges["groundedness"].MinScore;

    public static IEnumerable<TestDataRow<DescribeCase>> Cases() =>
        Dataset.Cases.Select(c => new TestDataRow<DescribeCase>(c, DisplayName: c.Id));

    [Test]
    [MethodDataSource(nameof(Cases))]
    public async Task DescriptionFollowsTheRules(DescribeCase c)
    {
        var result = await fixture.DescribeAsync(c);
        var description = result.Draft.Description;

        var details = new DescribeInputContext(c.Name, c.KeyFeatures);
        var request = new ChatMessage(ChatRole.User, "Write a product description for:\n" +
                                                      DescribeInputContext.Render(c.Name, c.KeyFeatures));

        await using var scenario = await fixture.DescribeReporting().CreateScenarioRunAsync(
            $"describe.{c.Id}", additionalTags: [result.PromptVersion, Dataset.DatasetVersion]);

        var evaluation = await scenario.EvaluateAsync(
            [request],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, description)),
            additionalContext: [details, new GroundednessEvaluatorContext(details.Rendered)]);
        UsageTracker.AddJudge(evaluation);

        var failures = new List<string>();
        foreach (var rule in DescribeRulesEvaluator.RuleNames)
        {
            var metric = evaluation.Get<BooleanMetric>(rule);
            if (metric.Value != true) failures.Add($"{rule}: {metric.Reason}");
        }

        var groundedness = evaluation.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);
        if (groundedness.Value is not { } score)
            failures.Add($"groundedness returned no score: {groundedness.Reason}");
        else if (score < MinGroundedness)
            failures.Add($"groundedness {score} < {MinGroundedness}: {groundedness.Reason}");

        // One assertion so a failure lists every broken rule, plus the description itself.
        await Assert.That(failures).IsEmpty()
            .Because($"{result.PromptVersion} wrote: {description}");
    }
}
