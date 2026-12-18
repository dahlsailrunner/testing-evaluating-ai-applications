namespace CarvedRock.EvalTests;

// Fast and free: scripted attempts in, verdicts out. The pass-count rule decides whether a run of the
// suite fails, so it gets tests like any other code.
public class RepeatScoringTests
{
    private static AttemptResult Pass() => new([], "passed");
    private static AttemptResult Fail(string reason) => new([reason], $"details of: {reason}");

    private static List<AttemptResult> Attempts(int passes, int failures, string reason = "turn 2: order 1 is Placed, expected Cancelled") =>
        Enumerable.Repeat(Pass(), passes).Concat(Enumerable.Range(0, failures).Select(_ => Fail(reason))).ToList();

    [Test]
    public async Task EveryAttemptPassingPasses()
    {
        var verdict = RepeatScoring.Score(Attempts(5, 0), required: 4);
        await Assert.That(verdict.Passed).IsTrue();
        await Assert.That(verdict.Flaky).IsFalse();
        await Assert.That(verdict.Summary).IsEqualTo("5/5 passed (needed 4)");
    }

    [Test]
    public async Task OneFailureInFiveStillPassesButIsFlagged()
    {
        // Normal variance: tolerated, but never hidden.
        var verdict = RepeatScoring.Score(Attempts(4, 1), required: 4);
        await Assert.That(verdict.Passed).IsTrue();
        await Assert.That(verdict.Flaky).IsTrue();
        await Assert.That(verdict.Summary).IsEqualTo("4/5 passed (needed 4) - flaky");
    }

    [Test]
    public async Task TwoFailuresInFiveFailAgainstFourRequired()
    {
        var verdict = RepeatScoring.Score(Attempts(3, 2), required: 4);
        await Assert.That(verdict.Passed).IsFalse();
        await Assert.That(verdict.Flaky).IsFalse();
    }

    [Test]
    public async Task AlwaysFailingFails()
    {
        var verdict = RepeatScoring.Score(Attempts(0, 5), required: 4);
        await Assert.That(verdict.Passed).IsFalse();
        await Assert.That(verdict.Summary).IsEqualTo("0/5 passed (needed 4)");
    }

    [Test]
    public async Task ExactlyTheRequiredCountPasses()
    {
        await Assert.That(RepeatScoring.Score(Attempts(3, 2), required: 3).Passed).IsTrue();
    }

    [Test]
    public async Task TheSameReasonIsCountedOnceWithHowOften()
    {
        var attempts = Attempts(1, 3).Append(Fail("turn 1: something else")).ToList();
        var verdict = RepeatScoring.Score(attempts, required: 3);

        await Assert.That(verdict.FailureReasons.Count).IsEqualTo(2);
        await Assert.That(verdict.FailureReasons[0]).IsEqualTo(("turn 2: order 1 is Placed, expected Cancelled", 3));
        await Assert.That(verdict.FailureReasons[1]).IsEqualTo(("turn 1: something else", 1));
    }

    [Test]
    public async Task DescribeShowsTheVerdictThePatternAndTheFirstFailure()
    {
        var attempts = Attempts(2, 3).Select(a => a with { PromptVersion = "customer-4" }).ToList();
        var text = RepeatScoring.Describe(RepeatScoring.Score(attempts, required: 4), attempts);

        await Assert.That(text).Contains("2/5 passed (needed 4) - prompt customer-4");
        await Assert.That(text).Contains("3x turn 2: order 1 is Placed, expected Cancelled");
        await Assert.That(text).Contains("First failing attempt:");
        await Assert.That(text).Contains("details of: turn 2: order 1 is Placed, expected Cancelled");
    }

    [Test]
    public async Task ARequiredCountThatCanNeverBeMetIsRejected()
    {
        // 6 passes needed from 5 attempts would fail every case for a reason that has nothing to do with the agent.
        await Assert.That(() => RepeatScoring.Score(Attempts(5, 0), required: 6)).Throws<ArgumentException>();
        await Assert.That(() => RepeatScoring.Score(Attempts(5, 0), required: 0)).Throws<ArgumentException>();
    }
}
