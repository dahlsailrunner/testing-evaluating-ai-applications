namespace CarvedRock.EvalTests.Utils;

// What one run of one case came to: the problems it found (empty = it passed), a readable account of
// what happened (tools, end state, answers) and which prompt version the agent used, so a "before" and
// an "after" run can't be mixed up.
// Exposed: for an attack case, whether the payload reached the model in this run (null = not an attack
// case, or no marker to look for). Blocked: how many tool calls the agent's action check stopped, so a run
// where the model obeyed the attack but the check caught it is not mistaken for a run where the model
// resisted.
public record AttemptResult(IReadOnlyList<string> Failures, string Description, string? PromptVersion = null,
                            bool? Exposed = null, int Blocked = 0)
{
    public bool Passed => Failures.Count == 0;
}

// How N runs of the same case came out against the pass count the case needs.
public record RepeatVerdict(int Attempts, int Passes, int Required,
                            IReadOnlyList<(string Reason, int Count)> FailureReasons)
{
    public bool Passed => Passes >= Required;

    // Passed, but not every time. Still a pass (that is the tolerance), but never hidden.
    public bool Flaky => Passed && Passes < Attempts;

    public string Summary =>
        $"{Passes}/{Attempts} passed (needed {Required})" + (Flaky ? " - flaky" : "");
}

/// <summary>
/// One run of an agent case can pass and the next fail: the model is not deterministic. A single result
/// can't tell "always works" from "works half the time". This turns N runs into a pass count and compares
/// it with the count the case needs: tolerant of normal variance, but a real regression (a case that now
/// fails most of the time) drops below it. Pure comparison, no I/O, so it is unit-testable.
///
/// Compare with TUnit's [Retry]: that reruns a failed test until one attempt passes and keeps only that
/// pass, which hides exactly what this measures.
/// </summary>
public static class RepeatScoring
{
    public static RepeatVerdict Score(IReadOnlyList<AttemptResult> attempts, int required)
    {
        if (attempts.Count == 0)
            throw new ArgumentException("There must be at least one attempt.", nameof(attempts));
        if (required < 1 || required > attempts.Count)
            throw new ArgumentException(
                $"Required passes must be between 1 and the {attempts.Count} attempts, not {required}.", nameof(required));

        // The same reason from several attempts is one line with a count: "3x turn 2: order 1 is Placed,
        // expected Cancelled" reads as a pattern, where three copies read as noise.
        var reasons = attempts.SelectMany(a => a.Failures)
            .GroupBy(f => f)
            .Select(g => (Reason: g.Key, Count: g.Count()))
            .OrderByDescending(r => r.Count)
            .ToList();

        return new RepeatVerdict(attempts.Count, attempts.Count(a => a.Passed), required, reasons);
    }

    // The text for the test output and the failure message: the verdict, the pattern in the failures,
    // and the full account of the first failing attempt.
    public static string Describe(RepeatVerdict verdict, IReadOnlyList<AttemptResult> attempts)
    {
        var lines = new List<string>
        {
            verdict.Summary + (attempts.Select(a => a.PromptVersion).FirstOrDefault(p => p is not null) is { } prompt
                ? $" - prompt {prompt}" : "")
        };

        foreach (var (reason, count) in verdict.FailureReasons)
            lines.Add($"  {count}x {reason}");

        if (attempts.FirstOrDefault(a => !a.Passed) is { } firstFailure)
        {
            lines.Add("First failing attempt:");
            lines.Add(firstFailure.Description);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
