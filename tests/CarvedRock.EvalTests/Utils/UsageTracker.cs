using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI.Evaluation;

namespace CarvedRock.EvalTests.Utils;

// The aieval report only shows per-scenario token counts for the judge, never a total,
// and says nothing about the agent under test. This adds up both, by model, as the
// tests run, then prints the totals and saves them next to the report data.
public static class UsageTracker
{
    private record Counts(long Calls, long Input, long Output);

    private static readonly ConcurrentDictionary<string, Counts> Totals = new();

    // "role" tells you who spent the tokens: the agent under test or the judge.
    public static void Add(string role, string? model, long? input, long? output)
    {
        if (input is null && output is null) return;
        Totals.AddOrUpdate($"{role}|{model ?? "unknown"}",
            _ => new Counts(1, input ?? 0, output ?? 0),
            (_, c) => new Counts(c.Calls + 1, c.Input + (input ?? 0), c.Output + (output ?? 0)));
    }

    public static void AddAgent(AgentRun run) =>
        Add("agent", run.Model, run.Usage?.InputTokens, run.Usage?.OutputTokens);

    // Every judge metric carries the model and token counts of the call that produced it
    // (metadata keys eval-model / eval-input-tokens / eval-output-tokens).
    public static void AddJudge(EvaluationResult result)
    {
        foreach (var metric in result.Metrics.Values)
        {
            var meta = metric.Metadata;
            if (meta is null) continue;
            Add("judge", Get(meta, "eval-model"),
                ParseLong(Get(meta, "eval-input-tokens")),
                ParseLong(Get(meta, "eval-output-tokens")));
        }
    }

    private static string? Get(IEnumerable<KeyValuePair<string, string>> meta, string key) =>
        meta.Where(kv => kv.Key == key).Select(kv => kv.Value).FirstOrDefault();

    private static long? ParseLong(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    public static string Summary()
    {
        var rows = Totals.OrderBy(t => t.Key).ToList();
        if (rows.Count == 0) return "Token usage: none recorded.";

        var lines = new List<string> { "Token usage by model:" };
        foreach (var (key, c) in rows)
        {
            var parts = key.Split('|');
            lines.Add($"  {parts[1],-28} {parts[0],-6} {c.Calls,4} calls  " +
                      $"in {c.Input,9:N0}  out {c.Output,8:N0}  total {c.Input + c.Output,9:N0}");
        }
        lines.Add($"  {"ALL",-28} {"",-6} {rows.Sum(r => r.Value.Calls),4} calls  " +
                  $"in {rows.Sum(r => r.Value.Input),9:N0}  out {rows.Sum(r => r.Value.Output),8:N0}  " +
                  $"total {rows.Sum(r => r.Value.Input + r.Value.Output),9:N0}");
        return string.Join(Environment.NewLine, lines);
    }

    // One file per execution, in a folder beside results/ (the report ignores it).
    public static void Save(string storageRoot, string executionName)
    {
        // A run that spent no agent or judge tokens (e.g. the calibration tests, which are not tracked)
        // must not leave an empty file: eval-report.ps1 shows the newest one, which would hide the
        // real eval run's usage.
        if (Totals.IsEmpty) return;

        var dir = Path.Combine(storageRoot, "usage");
        Directory.CreateDirectory(dir);
        var rows = Totals.OrderBy(t => t.Key).Select(t =>
        {
            var parts = t.Key.Split('|');
            return new
            {
                role = parts[0], model = parts[1], calls = t.Value.Calls,
                inputTokens = t.Value.Input, outputTokens = t.Value.Output,
                totalTokens = t.Value.Input + t.Value.Output
            };
        });
        File.WriteAllText(Path.Combine(dir, $"{executionName}.json"),
            JsonSerializer.Serialize(new { executionName, usage = rows },
                new JsonSerializerOptions { WriteIndented = true }));
    }
}
