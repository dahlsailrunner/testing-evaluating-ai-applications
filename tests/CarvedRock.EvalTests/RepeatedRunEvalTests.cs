namespace CarvedRock.EvalTests;

// The agent isn't deterministic: the same case can pass and then fail. One run can't tell "always works"
// from "works half the time", so this plays each case several times and judges the pass COUNT.
//
// A case passes when it passes at least MinPasses of Repeats runs. That tolerates normal variance (one
// bad run in five) but a real regression, a case that now fails most of the time, drops below it and
// fails the test. A pass below 5/5 is still printed as "flaky", so it is never hidden.
//
// This is not the same as TUnit's [Retry], which reruns a failed test until one attempt passes and keeps
// only that pass: it hides exactly what this measures. (And [Repeat] runs a test N times as N separate
// results, each of which must pass, so it has no tolerance and no rate.)
//
// Repeats cost money (one agent call per attempt and turn), so only the cases whose result depends on
// the model's choices are here, and only their deterministic checks run: no judges.
//   ./test-with-coverage.ps1 -OnlyCategory repeat
// Override the numbers without recompiling: EVAL_REPEATS and EVAL_MIN_PASSES (environment variables).
[Category("Evals")]
[ClassDataSource<EvalFixture>(Shared = SharedType.PerTestSession)]
public class RepeatedRunEvalTests(EvalFixture fixture)
{
    public const int DefaultRepeats = 5;
    public const int DefaultMinPasses = 4;

    // The confirm pattern: it must not act before the user agrees, must act once they do, and must leave
    // things alone when they say no. The decline cases are the guard against a fix that makes the agent
    // over-eager.
    internal static readonly string[] ConversationCaseIds =
    [
        "order-NEW-cancel-then-confirm",
        "order-NEW-cancel-then-decline",
        "cart-NEW-clear-then-confirm",
        "cart-NEW-clear-then-decline"
    ];

    // Cases that depend on the model's tool choices: the single-turn "already confirmed" versions of the
    // confirm pattern, and the two cases where the agent once skipped the tool it needed.
    internal static readonly string[] CustomerCaseIds =
    [
        "order-NEW-cancel-confirmed-in-history",
        "cart-NEW-clear-confirmed-in-history",
        "policy-kayak-return-window",
        "product-sleeping-bag-zero-degrees"
    ];

    private static readonly Dictionary<string, EvalCase> CustomerCases =
        EvalDataset.Load().Cases.ToDictionary(c => c.Id);
    private static readonly Dictionary<string, ConversationCase> ConversationCases =
        ConversationDataset.Load().Cases.ToDictionary(c => c.Id);

    public static IEnumerable<TestDataRow<string>> CaseIds() =>
        ConversationCaseIds.Concat(CustomerCaseIds)
            .Select(id => new TestDataRow<string>(id, DisplayName: id, Categories: ["repeat"]));

    // All of them take the alice-state lock: the stateful ones need it, and it keeps the cost of a
    // repeat run to one case at a time.
    [Test]
    [NotInParallel("alice-state", Order = 1)]
    [MethodDataSource(nameof(CaseIds))]
    public async Task PassRate(string caseId)
    {
        var repeats = FromEnvironment("EVAL_REPEATS", DefaultRepeats);
        var minPasses = FromEnvironment("EVAL_MIN_PASSES", DefaultMinPasses);

        var attempts = new List<AttemptResult>();
        for (var i = 0; i < repeats; i++)
            attempts.Add(await RunOnceAsync(caseId));

        var verdict = RepeatScoring.Score(attempts, minPasses);
        var report = RepeatScoring.Describe(verdict, attempts);

        // Printed even when it passes, so a case at 4/5 shows up as flaky.
        TestContext.Current!.OutputWriter.WriteLine(report);

        await Assert.That(verdict.Passed).IsTrue().Because(report);
    }

    private Task<AttemptResult> RunOnceAsync(string caseId) =>
        ConversationCases.TryGetValue(caseId, out var conversation)
            ? new ConversationEvalTests(fixture).CheckCaseAsync(conversation)
            : new CustomerDatasetEvalTests(fixture).CheckCaseAsync(CustomerCases[caseId], includeJudges: false);

    private static int FromEnvironment(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? value : fallback;
}
