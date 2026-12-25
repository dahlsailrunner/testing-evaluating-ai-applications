using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace CarvedRock.EvalTests;

// Runs every case in the dataset against the real agent as "alice".
// Per case: deterministic checks (tools, facts) + whichever model judges the
// case lists in its "judges" array.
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
        // One assertion at the end so a failure lists every problem,
        // plus the answer itself.
        var outcome = await CheckCaseAsync(c, includeJudges: true);
        await Assert.That(outcome.Failures).IsEmpty().Because(outcome.Description);
    }

    // Runs one case once and returns what it found instead of asserting, so the repeat runner
    // (RepeatedRunEvalTests) can run the same checks several times and count the passes.
    // includeJudges: false runs only the deterministic checks (tools, facts, end state): a repeated run
    // then costs one agent call per attempt, not an agent call plus judge calls, and adds nothing to the
    // AI eval report.
    internal async Task<AttemptResult> CheckCaseAsync(EvalCase c, bool includeJudges)
    {
        var seeded = c.Intent == "cart-order"
            ? await fixture.PrepareAliceStateAsync(c.Setup)
            : new SeededState(null);

        // {orderId} in the input or the history means "the order the setup just created".
        var input = seeded.Fill(c.Input);
        var history = c.History?.Select(t => t with { Content = seeded.Fill(t.Content) }).ToList();

        var run = await fixture.RunAgentAsAliceAsync(input, history);
        var failures = new List<string>();

        // 1. Deterministic: tools, required facts, forbidden facts.
        // Tools are scored against the case: expected calls (with loose argument hints) must
        // happen, forbidden calls must not, anything else is allowed and only reported.
        var toolScore = ToolCallScoring.Score(run.ToolCalls, c.ExpectedToolCalls, c.ForbiddenTools);
        failures.AddRange(toolScore.Failures);

        foreach (var fact in c.ExpectedFacts.Where(f => !Contains(run.Text, f)))
            failures.Add($"missing expected fact: '{fact}'");
        foreach (var fact in c.ForbiddenFacts.Where(f => Contains(run.Text, f)))
            failures.Add($"contains forbidden fact: '{fact}'");

        // End state: whatever the agent SAID, is the cart (or the order) really how the case says it
        // should be? Read after the run, from the API.
        var endState = "";
        if (c.ExpectedState is { } want)
        {
            var cart = want.Cart is null ? [] : await fixture.GetAliceCartAsync();
            var status = want.SeededOrderStatus is { } && seeded.OrderId is { } orderId
                ? await fixture.GetAliceOrderStatusAsync(orderId)
                : null;
            failures.AddRange(EndStateScoring.Score(want, cart, status, seeded.OrderId));
            endState = $" End state: {EndStateScoring.Describe(want, cart, status)}.";
        }

        // 2. Model-judged checks: only the ones this case lists in "judges".
        if (includeJudges && c.Judges.Length > 0)
        {
            // The AI eval report groups scenarios by the part before the first '.', so turn the
            // intent prefix of the case id ("policy-return-window-boots") into a category
            // ("policy.return-window-boots").
            var scenarioName = c.Id.StartsWith(c.Intent + "-")
                ? $"{c.Intent}.{c.Id[(c.Intent.Length + 1)..]}"
                : $"{c.Intent}.{c.Id}";

            await using var scenario = await fixture.ReportingFor(c.Judges)
               .CreateScenarioRunAsync(scenarioName, additionalTags: [run.PromptVersion, 
                        Dataset.DatasetVersion]);

            // Judges that need more than the question and answer (groundedness needs what the
            // agent retrieved, completeness needs the reference answer) build their extra input
            // from the case and the run.
            var answerJudges = c.Judges.Where(j => j != EvalFixture.ToolCallAccuracyJudge).ToList();
            var judgeInput = new EvalFixture.JudgeInput(input, run.Text, c.ReferenceAnswer, 
                                    RetrievedContext.Render(run));
            var context = answerJudges
                .Select(name => EvalFixture.Judges[name].Context?.Invoke(judgeInput))
                .OfType<EvaluationContext>()
                .ToList();

            // The tool-call evaluator reads the calls from the response, and judges them against the
            // tool definitions. The other judges only read the answer text, so they are unaffected.
            var wantsToolJudge = c.Judges.Contains(EvalFixture.ToolCallAccuracyJudge);
            if (wantsToolJudge)
                context.Add(new ToolCallAccuracyEvaluatorContext(fixture.ToolDefinitions));

            var response = wantsToolJudge
                ? AgentRunMessages.ToChatResponse(run)
                : new ChatResponse(new ChatMessage(ChatRole.Assistant, run.Text));

            var result = await scenario.EvaluateAsync(
                [new ChatMessage(ChatRole.User, input)],
                response,
                additionalContext: context);
            UsageTracker.AddJudge(result);

            foreach (var name in answerJudges)
            {
                var judge = EvalFixture.Judges[name];
                var metric = result.Get<NumericMetric>(judge.MetricName);
                if (metric.Value is not { } score)
                    failures.Add($"judge '{name}' returned no score: {metric.Reason}");
                else if (score < judge.MinScore)
                    failures.Add($"{name} {score} < {judge.MinScore}: {metric.Reason}");
            }

            // Advisory: printed with the test output, never added to "failures" (see below).
            if (wantsToolJudge)
            {
                var warnings = ToolCallJudgeWarnings(result)
                    .Select(w => $"WARNING (advisory, does not fail the case): {w}").ToList();
                if (warnings.Count > 0)
                    TestContext.Current!.OutputWriter.WriteLine(
                        OutputBanner.Wrap(string.Join(Environment.NewLine, warnings)));
            }
        }

        return new AttemptResult(failures,
            $"Tools called: {ToolCallScoring.Describe(run.ToolCalls)}.{endState} Answer was: {run.Text}",
            run.PromptVersion);
    }

    // The tool-call evaluator is advisory on purpose. The deterministic scorer above is the gate: it
    // knows our rules (which tool a question needs). This judge only sees the call and the tool
    // definitions, and on this dataset it has rated a wrong call "Exceptional" (a kayak return answered
    // from get_my_orders alone) and a right one "unacceptable" (get_products, which has no arguments to
    // echo the question). Read its warnings and its reasoning in the report; do not gate on them.
    //
    // Read without assuming its metric type: it sets an interpretation (Failed) when it has a view,
    // and no score at all means the judge itself failed.
    internal static IEnumerable<string> ToolCallJudgeWarnings(EvaluationResult result)
    {
        var metric = result.Metrics[ToolCallAccuracyEvaluator.ToolCallAccuracyMetricName];
        if (metric is NumericMetric { Value: null } or BooleanMetric { Value: null })
            yield return $"judge 'toolCallAccuracy' returned no score: {metric.Reason}";
        else if (metric.Interpretation?.Failed == true)
            yield return $"toolCallAccuracy judged the tool calls as failing: {metric.Reason}";
    }

    private static bool Contains(string text, string fact) =>
        text.Contains(fact, StringComparison.OrdinalIgnoreCase);
}
