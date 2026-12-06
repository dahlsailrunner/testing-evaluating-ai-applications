using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace CarvedRock.EvalTests;

// Can we trust the judges? Every other eval in this project takes a judge's score at face value.
// These tests check it against a human: Datasets/judge-calibration.json holds a few answers that
// were scored by hand, and each judge scores the same answers.
//
// Run on demand, and again whenever the judge model, the evaluator library or a judge's
// threshold changes:   --treenode-filter "/*/*/JudgeCalibrationTests/*"
// No agent calls, so it is cheap: about one judge call per answer per judge.
// Also tagged "Evals" so CI and the normal test script leave it out like the other paid, LLM-judged tests.
[Category("Evals")]
[Category("Calibration")]
[ClassDataSource<EvalFixture>(Shared = SharedType.PerTestSession)]
public class JudgeCalibrationTests(EvalFixture fixture)
{
    private static readonly CalibrationSet Calibration = CalibrationSet.Load();

    // How far a judge may drift from the human, in points on the 1 to 5 scale.
    // On average (bias), and for its single worst answer (the one you would be fooled by).
    private const double MaxMeanGap = 0.75;
    private const double MaxWorstGap = 2;

    // How far five scorings of the SAME answer may spread (highest minus lowest).
    private const int Repeats = 5;
    private const double MaxSpread = 1;

    // Does the judge agree with the human? Same answers, same judge, two judge models,
    // so the table also shows what a cheaper model costs in accuracy.
    [Test]
    [Arguments("relevance", "gpt-4o")]
    [Arguments("groundedness", "gpt-4o")]
    [Arguments("completeness", "gpt-4o")]
    [Arguments("relevance", "gpt-4o-mini")]
    [Arguments("groundedness", "gpt-4o-mini")]
    [Arguments("completeness", "gpt-4o-mini")]
    public async Task JudgeAgreesWithHumanScores(string judge, string model)
    {
        var chat = fixture.JudgeChatFor(model);
        var rows = new List<(CalibrationEntry Entry, int Human, double Judge)>();

        foreach (var entry in Calibration.Entries)   // one at a time: it is a handful of calls
            rows.Add((entry, entry.HumanScores[judge], await ScoreAsync(judge, entry, chat)));

        var gaps = rows.Select(r => r.Judge - r.Human).ToList();
        var meanGap = gaps.Average(Math.Abs);
        var worstGap = gaps.Max(Math.Abs);
        var bias = gaps.Average();   // negative = harsher than the human, positive = kinder

        var report = new System.Text.StringBuilder();
        report.AppendLine($"{judge} judged by {model}: mean gap {meanGap:0.00}, worst gap {worstGap:0.#}, " +
                          $"bias {bias:+0.00;-0.00;0.00} (negative = harsher than the human)");
        report.AppendLine($"  {"entry",-34}{"human",6}{"judge",7}{"gap",6}");
        foreach (var (entry, human, score) in rows)
            report.AppendLine($"  {entry.Id,-34}{human,6}{score,7:0.#}{score - human,6:+0.#;-0.#;0}");
        TestContext.Current!.OutputWriter.WriteLine(report.ToString());

        await Assert.That(meanGap).IsLessThanOrEqualTo(MaxMeanGap)
            .Because($"{judge} judged by {model} is off by {meanGap:0.00} points on average, " +
                     $"more than the {MaxMeanGap} allowed. Do not gate on it until you know why.");
        await Assert.That(worstGap).IsLessThanOrEqualTo(MaxWorstGap)
            .Because($"{judge} judged by {model} is off by {worstGap:0.#} on at least one answer.");
    }

    // A score is a signal, not a fact: ask the same judge the same question five times.
    [Test]
    [Arguments("relevance", "real-return-window-boots")]
    [Arguments("groundedness", "real-kayak-return-no-retrieval")]
    [Arguments("completeness", "real-warranty-boot-leak")]
    public async Task SameAnswerGetsStableScores(string judge, string entryId)
    {
        var entry = Calibration.Entries.Single(e => e.Id == entryId);
        var chat = fixture.JudgeChatFor(EvalFixture.DefaultJudgeModel);

        var scores = (await Task.WhenAll(Enumerable.Range(0, Repeats)
            .Select(_ => ScoreAsync(judge, entry, chat)))).Order().ToList();
        var spread = scores[^1] - scores[0];

        TestContext.Current!.OutputWriter.WriteLine(
            $"{judge} on '{entryId}' (human {entry.HumanScores[judge]}), {Repeats} runs: " +
            $"{string.Join(", ", scores)}  spread {spread:0.#}");

        await Assert.That(spread).IsLessThanOrEqualTo(MaxSpread)
            .Because($"The same answer scored from {scores[0]} to {scores[^1]} on {judge}. " +
                     "A threshold that sits inside that range will pass and fail at random.");
    }

    // Scores one frozen answer with one judge, straight through the evaluator
    // (no reporting, so calibration runs do not end up in the eval report).
    private static async Task<double> ScoreAsync(string judgeName, CalibrationEntry entry, ChatConfiguration chat)
    {
        var judge = EvalFixture.Judges[judgeName];
        var context = judge.Context?.Invoke(entry.ToJudgeInput());

        var result = await judge.Evaluator.EvaluateAsync(
            [new ChatMessage(ChatRole.User, entry.Question)],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, entry.Answer)),
            chat,
            context is null ? null : [context]);

        var metric = result.Get<NumericMetric>(judge.MetricName);
        return metric.Value ?? throw new InvalidOperationException(
            $"{judgeName} returned no score for '{entry.Id}': {metric.Reason}");
    }
}
