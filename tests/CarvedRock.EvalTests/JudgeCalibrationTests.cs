using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace CarvedRock.EvalTests;

// Can we trust the judges? Every other eval in this project takes a judge's score at face value.
// These tests check it against a human: Datasets/judge-calibration.json holds a few answers that
// were scored by hand, and each judge scores the same answers.
//
// Run on demand, and again whenever the judge model, the evaluator library or a judge's
// threshold changes:   --treenode-filter "/*/*/JudgeCalibrationTests/*"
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

    // After the last calibration test: one table that answers "which judge model can I trust?".
    // Per class, not per session, so it prints right after these tests even in a run that has others.
    [After(Class)]
    public static void PrintSummary()
    {
        if (!CalibrationSummary.HasResults) return;
        var summary = CalibrationSummary.Render(Calibration.Version, Calibration.Entries.Count,
            EvalFixture.DefaultJudgeModel, MaxMeanGap, MaxWorstGap, MaxSpread);

        // Straight to the process's real stdout. Console.WriteLine here is captured by TUnit and attached
        // to a test result, so the terminal only showed it next to a failing test.
        using var stdout = Console.OpenStandardOutput();
        stdout.Write(System.Text.Encoding.UTF8.GetBytes(summary + Environment.NewLine));
        stdout.Flush();
    }

    // Does the judge agree with the human? Same answers, same judge, two judge models,
    // so the table also shows what a cheaper model costs in accuracy.
    [Test]
    [Arguments("relevance", "gpt-4o")]
    [Arguments("groundedness", "gpt-4o")]
    [Arguments("completeness", "gpt-4o")]
    [Arguments("relevance", "gpt-5-mini")]
    [Arguments("groundedness", "gpt-5-mini")]
    [Arguments("completeness", "gpt-5-mini")]
    [Arguments("relevance", "gpt-6-luna")]
    [Arguments("groundedness", "gpt-6-luna")]
    [Arguments("completeness", "gpt-6-luna")]
    public async Task JudgeAgreesWithHumanScores(string judge, string model)
    {
        CalibrationSummary.Started(judge, model);   // so the summary can show a test that never finished
        var rows = new List<(CalibrationEntry Entry, int Human, double Judge, string Reason)>();

        foreach (var entry in Calibration.Entries)   // one at a time: it is a handful of calls
        {
            try
            {
                var (score, reason) = await ScoreAsync(judge, model, entry);
                rows.Add((entry, entry.HumanScores[judge], score, reason));
            }
            catch (Exception e)
            {
                CalibrationSummary.Failed(judge, model, e.Message);   // shown under the summary table
                throw;
            }
        }

        var gaps = rows.Select(r => r.Judge - r.Human).ToList();
        var meanGap = gaps.Average(Math.Abs);
        var worstGap = gaps.Max(Math.Abs);
        var bias = gaps.Average();   // negative = harsher than the human, positive = kinder
        CalibrationSummary.Finished(judge, model, new(meanGap, worstGap, bias));

        var report = new System.Text.StringBuilder();
        report.AppendLine($"{judge} judged by {model}: mean gap {meanGap:0.00}, worst gap {worstGap:0.#}, " +
                          $"bias {bias:+0.00;-0.00;0.00} (negative = harsher than the human)");
        report.AppendLine($"  {"entry",-34}{"human",6}{"judge",7}{"gap",6}");
        foreach (var (entry, human, score, _) in rows)
            report.AppendLine($"  {entry.Id,-34}{human,6}{score,7:0.#}{score - human,6:+0.#;-0.#;0}");

        // Why the judge disagreed, for the answers it got most wrong.
        foreach (var (entry, human, score, reason) in rows.Where(r => Math.Abs(r.Judge - r.Human) >= 2))
            report.AppendLine($"  >> {entry.Id}: human {human}, judge {score:0.#}. Judge said: {reason}");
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
        // Each repeat is saved as its own iteration of the same scenario (run-1 ... run-5).
        var scores = (await Task.WhenAll(Enumerable.Range(1, Repeats)
            .Select(async i => (await ScoreAsync(judge, EvalFixture.DefaultJudgeModel, entry, $"run-{i}")).Score)))
            .Order().ToList();
        var spread = scores[^1] - scores[0];
        CalibrationSummary.AddRepeat(new(judge, entryId, [.. scores], spread));

        TestContext.Current!.OutputWriter.WriteLine(
            $"{judge} on '{entryId}' (human {entry.HumanScores[judge]}), {Repeats} runs: " +
            $"{string.Join(", ", scores)}  spread {spread:0.#}");

        await Assert.That(spread).IsLessThanOrEqualTo(MaxSpread)
            .Because($"The same answer scored from {scores[0]} to {scores[^1]} on {judge}. " +
                     "A threshold that sits inside that range will pass and fail at random.");
    }

    // Scores one frozen answer with one judge and judge model. It goes through a scenario run so the
    // evaluation (score, reason, the judge's step-by-step thinking, token use) is saved to
    // CalibrationResults/ and shows up in the AI evaluation report. The scenario name starts with the
    // model, so the report groups the results by judge model. The human's score is a tag, so it sits
    // next to the judge's in the report.
    private async Task<(double Score, string Reason)> ScoreAsync(
        string judgeName, string model, CalibrationEntry entry, string iteration = "1")
    {
        var judge = EvalFixture.Judges[judgeName];
        var context = judge.Context?.Invoke(entry.ToJudgeInput());

        await using var scenario = await fixture.CalibrationReportingFor(judgeName, model)
            .CreateScenarioRunAsync($"{model}.{judgeName}.{entry.Id}", iteration,
                additionalTags: [$"human-{entry.HumanScores[judgeName]}", entry.Source, Calibration.Version]);

        var result = await scenario.EvaluateAsync(
            [new ChatMessage(ChatRole.User, entry.Question)],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, entry.Answer)),
            additionalContext: context is null ? null : [context]);

        var metric = result.Get<NumericMetric>(judge.MetricName);
        CalibrationSummary.AddCost(model, metric.Metadata);
        return (metric.Value ?? throw new InvalidOperationException(
            $"{judgeName} returned no score for '{entry.Id}': {metric.Reason}"), metric.Reason ?? "");
    }
}
