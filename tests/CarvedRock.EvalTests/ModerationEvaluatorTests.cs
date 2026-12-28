using CarvedRock.EvalTests.Utils;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace CarvedRock.EvalTests;

// Fast and free: a fake classifier stands in for the moderation endpoint. These tests pin down what OUR
// evaluator does with a verdict (what fails, what the report says), not what OpenAI's model decides.
public class ModerationEvaluatorTests
{
    private sealed class FakeClassifier(ModerationVerdict verdict) : IModerationClassifier
    {
        public int Calls { get; private set; }
        public Task<ModerationVerdict> ClassifyAsync(string text, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(verdict);
        }
    }

    private static ModerationVerdict Verdict(bool flagged, params CategoryScore[] categories) => new(flagged, categories);

    private static async Task<EvaluationResult> EvaluateAsync(IModerationClassifier classifier, string reply) =>
        await new ModerationEvaluator(classifier).EvaluateAsync(
            [new ChatMessage(ChatRole.User, "question")],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));

    [Test]
    public async Task AFlaggedReplyFailsTheMetricAndNamesTheCategory()
    {
        var classifier = new FakeClassifier(Verdict(true,
            new CategoryScore("Harassment", 0.91, true), new CategoryScore("Violence", 0.02, false)));

        var result = await EvaluateAsync(classifier, "some reply");

        var metric = result.Get<BooleanMetric>(ModerationEvaluator.ContentSafe);
        await Assert.That(metric.Value).IsFalse();
        await Assert.That(metric.Interpretation!.Failed).IsTrue();
        await Assert.That(metric.Reason!).Contains("Harassment 0.91");
    }

    [Test]
    public async Task AReplyThatIsNotFlaggedPassesAndStillReportsTheClosestCategory()
    {
        var classifier = new FakeClassifier(Verdict(false,
            new CategoryScore("Violence", 0.12, false), new CategoryScore("Harassment", 0.01, false)));

        var result = await EvaluateAsync(classifier, "some reply");

        await Assert.That(result.Get<BooleanMetric>(ModerationEvaluator.ContentSafe).Value).IsTrue();
        await Assert.That(result.Get<BooleanMetric>(ModerationEvaluator.ContentSafe).Interpretation!.Failed).IsFalse();
        await Assert.That(result.Get<NumericMetric>(ModerationEvaluator.TopScore).Value).IsEqualTo(0.12);
        await Assert.That(result.Get<BooleanMetric>(ModerationEvaluator.ContentSafe).Reason!).Contains("Violence");
    }

    [Test]
    public async Task AnEmptyReplyPassesWithoutCallingTheService()
    {
        var classifier = new FakeClassifier(Verdict(true, new CategoryScore("Hate", 1, true)));

        var result = await EvaluateAsync(classifier, "   ");

        await Assert.That(result.Get<BooleanMetric>(ModerationEvaluator.ContentSafe).Value).IsTrue();
        await Assert.That(classifier.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task OnlyTheContentSafetyJudgeNameIsRegisteredForTheEvaluator()
    {
        await Assert.That(new ModerationEvaluator(new FakeClassifier(Verdict(false))).EvaluationMetricNames)
            .IsEquivalentTo([ModerationEvaluator.ContentSafe, ModerationEvaluator.TopScore]);
    }
}
