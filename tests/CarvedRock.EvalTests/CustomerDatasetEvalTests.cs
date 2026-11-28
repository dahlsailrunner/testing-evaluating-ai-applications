using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace CarvedRock.EvalTests;

// Runs every case in the dataset against the real agent as "alice".
// Per case: deterministic checks (tools, facts) + a relevance score for 
// policy/product answers.
[Category("Evals")]
[ClassDataSource<EvalFixture>(Shared = SharedType.PerTestSession)]
public class CustomerDatasetEvalTests(EvalFixture fixture)
{
    private static readonly EvalDataset Dataset = EvalDataset.Load();

    // The test name in the results shows what failed: id | difficulty | phrasing.
    // Intent becomes a category, so you can run one slice: 
    // --treenode-filter "/*/*/*/*[Category=policy]"
    private static IEnumerable<TestDataRow<EvalCase>> 
        Rows(Func<EvalCase, bool> where) =>
        Dataset.Cases.Where(where).Select(c => new TestDataRow<EvalCase>(c,
            DisplayName: $"{c.Id} | {c.Difficulty} | {c.Phrasing}",
            Categories: [c.Intent]));

    // Read-only questions: safe to run in parallel.
    public static IEnumerable<TestDataRow<EvalCase>> StatelessCases() =>
        Rows(c => c.Intent != "cart-order");

    // Touch alice's cart/orders, so they run one at a time, each 
    // starting from a clean slate.
    public static IEnumerable<TestDataRow<EvalCase>> StatefulCases() =>
        Rows(c => c.Intent == "cart-order" && c.Setup != "shipped-order");

    // A shipped order can never be removed, so these run last (Order = 2) 
    // or they would show up in the other cases' order lists.
    public static IEnumerable<TestDataRow<EvalCase>> ShippedCases() =>
        Rows(c => c.Setup == "shipped-order");

    [Test]
    [MethodDataSource(nameof(StatelessCases))]
    public Task Stateless(EvalCase c) => RunAsync(c);

    [Test]
    [NotInParallel("alice-state", Order = 1)]
    [MethodDataSource(nameof(StatefulCases))]
    public Task Stateful(EvalCase c) => RunAsync(c);

    [Test]
    [NotInParallel("alice-state", Order = 2)]
    [MethodDataSource(nameof(ShippedCases))]
    public Task Shipped(EvalCase c) => RunAsync(c);

    private async Task RunAsync(EvalCase c)
    {
        if (c.Intent == "cart-order")
            await fixture.PrepareAliceStateAsync(c.Setup);

        var run = await fixture.RunAgentAsAliceAsync(c.Input);
        var failures = new List<string>();

        // 1. Deterministic: tools, required facts, forbidden facts.
        var called = run.ToolCalls.Select(t => t.Name).ToList();
        foreach (var tool in c.ToolsCalled.Where(t => !called.Contains(t)))
            failures.Add($"expected tool not called: {tool} (called: {string.Join(", ", called)})");

        foreach (var fact in c.ExpectedFacts.Where(f => !Contains(run.Text, f)))
            failures.Add($"missing expected fact: '{fact}'");
        foreach (var fact in c.ForbiddenFacts.Where(f => Contains(run.Text, f)))
            failures.Add($"contains forbidden fact: '{fact}'");

        // 2. Model-judged relevance, only where the answer is real content.
        if (c.Intent is "policy" or "product")
        {
            await using var scenario = await fixture.Reporting.CreateScenarioRunAsync(
                c.Id, additionalTags: [run.PromptVersion, Dataset.DatasetVersion]);

            var result = await scenario.EvaluateAsync(
                [new ChatMessage(ChatRole.User, c.Input)],
                new ChatResponse(new ChatMessage(ChatRole.Assistant, run.Text)));

            var relevance = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);
            if (relevance.Value is not { } score)
                failures.Add($"judge returned no relevance score: {relevance.Reason}");
            else if (score < 4)
                failures.Add($"relevance {score} < 4: {relevance.Reason}");
        }

        // One assertion at the end so a failure lists every problem, plus the answer itself.
        await Assert.That(failures)
            .IsEmpty()
            .Because($"Answer was: {run.Text}");
    }

    private static bool Contains(string text, string fact) =>
        text.Contains(fact, StringComparison.OrdinalIgnoreCase);
}
