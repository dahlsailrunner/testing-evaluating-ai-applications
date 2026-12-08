using System.Collections.Concurrent;
using System.Text;

namespace CarvedRock.EvalTests.Utils;

// Rolls the individual calibration tests up into one table printed at the end of the run, so the
// question "should I change the judge model?" has a one-screen answer: for each judge model, is it
// within the agreement thresholds on every judge, and how does it compare with the current one?
// The per-test output (human vs judge, answer by answer) is still there for finding out why.
public static class CalibrationSummary
{
    public record Agreement(double MeanGap, double WorstGap, double Bias);
    public record Repeat(string Judge, string EntryId, double[] Scores, double Spread);

    // null = the test started but never finished (e.g. the model returned no score or the call failed).
    private static readonly ConcurrentDictionary<(string Judge, string Model), Agreement?> Agreements = new();
    private static readonly ConcurrentBag<Repeat> Repeats = [];

    private static readonly ConcurrentDictionary<(string Judge, string Model), string> Errors = new();

    private record Cost(long Calls, long Input, long Output, double Milliseconds);
    private static readonly ConcurrentDictionary<string, Cost> Costs = new();

    // Every judge result carries the token counts and duration of the call that made it
    // (metadata keys eval-input-tokens / eval-output-tokens / eval-duration-ms), keyed here by the
    // model we asked for. A reasoning model's output count includes whatever the API reports for it.
    public static void AddCost(string model, IEnumerable<KeyValuePair<string, string>>? metadata)
    {
        if (metadata is null) return;
        var meta = metadata.ToDictionary(kv => kv.Key, kv => kv.Value);
        long Num(string key) => meta.TryGetValue(key, out var v) &&
            long.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        var ms = meta.TryGetValue("eval-duration-ms", out var d) &&
            double.TryParse(d, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : 0;

        var (input, output) = (Num("eval-input-tokens"), Num("eval-output-tokens"));
        if (input == 0 && output == 0) return;
        Costs.AddOrUpdate(model, _ => new Cost(1, input, output, ms),
            (_, c) => new Cost(c.Calls + 1, c.Input + input, c.Output + output, c.Milliseconds + ms));
    }

    public static void Started(string judge, string model) => Agreements.TryAdd((judge, model), null);
    public static void Failed(string judge, string model, string message) => Errors[(judge, model)] = message;
    public static void Finished(string judge, string model, Agreement result) => Agreements[(judge, model)] = result;
    public static void AddRepeat(Repeat repeat) => Repeats.Add(repeat);

    public static bool HasResults => !Agreements.IsEmpty || !Repeats.IsEmpty;

    public static string Render(string version, int answers, string currentModel,
                                double maxMeanGap, double maxWorstGap, double maxSpread)
    {
        var judges = EvalFixture.Judges.Keys.ToList();
        var models = Agreements.Keys.Select(k => k.Model).Distinct()
            .OrderBy(m => m == currentModel ? 0 : 1).ThenBy(m => m).ToList();

        bool Ok(Agreement? a) => a is not null && a.MeanGap <= maxMeanGap && a.WorstGap <= maxWorstGap;
        Agreement? Get(string judge, string model) =>
            Agreements.TryGetValue((judge, model), out var a) ? a : null;
        string Cell(string judge, string model)
        {
            if (!Agreements.ContainsKey((judge, model))) return "-";
            var a = Get(judge, model);
            return a is null ? "ERROR" : $"{a.MeanGap:0.00} / {a.WorstGap:0.#}  {(Ok(a) ? "ok" : "FAIL")}";
        }

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"=== Judge calibration summary ({answers} hand-scored answers, {version}) ===");
        sb.AppendLine($"Gap to the human, mean / worst, in points. ok = mean <= {maxMeanGap} and worst <= {maxWorstGap}.");
        sb.AppendLine();

        const int modelWidth = 16, cellWidth = 20;
        sb.Append("".PadRight(modelWidth));
        foreach (var j in judges) sb.Append(j.PadRight(cellWidth));
        sb.AppendLine($"vs {currentModel}, then verdict");

        foreach (var m in models)
        {
            sb.Append((m == currentModel ? m + " *" : m).PadRight(modelWidth));
            foreach (var j in judges) sb.Append(Cell(j, m).PadRight(cellWidth));

            var failing = judges.Where(j => Agreements.ContainsKey((j, m)) && !Ok(Get(j, m))).ToList();
            var verdict = failing.Count == 0
                ? "trusted on every judge"
                : "not trusted: " + string.Join(", ", failing.Select(j =>
                    Get(j, m) is null ? $"{j} (error)" : j + Lean(Get(j, m)!)));

            var comparison = "";
            if (m != currentModel && judges.All(j => Get(j, currentModel) is not null && Get(j, m) is not null))
            {
                var better = judges.Count(j => Get(j, m)!.MeanGap < Get(j, currentModel)!.MeanGap);
                var worse = judges.Count(j => Get(j, m)!.MeanGap > Get(j, currentModel)!.MeanGap);
                comparison = $"closer to the human on {better}, further on {worse}; ";
            }
            sb.AppendLine(comparison + verdict);
        }
        sb.AppendLine($"* current judge model (EvalFixture.{nameof(EvalFixture.DefaultJudgeModel)})");

        // A judge that errors is a finding too: a judge that sometimes returns no score cannot gate anything.
        foreach (var ((judge, model), message) in Errors.OrderBy(e => e.Key.Model).ThenBy(e => e.Key.Judge))
            sb.AppendLine($"  ERROR {model} / {judge}: {message}");

        if (!Costs.IsEmpty)
        {
            sb.AppendLine();
            sb.AppendLine("Judge cost by model. Per-call averages compare models; totals include every call in this run");
            sb.AppendLine($"(the repeat scoring below adds calls to {currentModel} only).");
            sb.AppendLine($"  {"model",-14}{"calls",6}{"avg in",9}{"avg out",9}{"avg sec",9}{"total tokens",14}");
            foreach (var m in models.Where(Costs.ContainsKey))
            {
                var c = Costs[m];
                sb.AppendLine($"  {m,-14}{c.Calls,6}{c.Input / (double)c.Calls,9:N0}{c.Output / (double)c.Calls,9:N0}" +
                              $"{c.Milliseconds / c.Calls / 1000,9:0.0}{c.Input + c.Output,14:N0}");
            }
        }

        if (!Repeats.IsEmpty)
        {
            sb.AppendLine();
            sb.AppendLine($"Same answer scored repeatedly by {currentModel} (spread = highest minus lowest, ok = <= {maxSpread}):");
            foreach (var r in Repeats.OrderBy(r => r.Judge))
                sb.AppendLine($"  {r.Judge,-13}{r.EntryId,-34}{string.Join(", ", r.Scores)}   spread {r.Spread:0.#}  " +
                              (r.Spread <= maxSpread ? "ok" : "UNSTABLE"));
        }

        sb.AppendLine();
        sb.AppendLine("How to read this: a model that is 'trusted on every judge' is a safe candidate; it is not proof.");
        sb.AppendLine("The set is a few answers scored by one person, and judge scores move from run to run, so run it");
        sb.AppendLine("again before switching, and look at the per-test tables and the AI evaluation report for why a gap exists.");
        return sb.ToString();
    }

    // Names the direction when a judge is clearly harsher or kinder than the human.
    private static string Lean(Agreement a) =>
        a.Bias <= -0.5 ? " (harsher than you)" : a.Bias >= 0.5 ? " (kinder than you)" : "";
}
