using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// One input for POST /agent/describe. There is no expected output: a description has no single right
// answer, so the evaluators check rules (and grounding in the key features) instead.
public record DescribeCase(string Id, string Name, string Category, string[] KeyFeatures, string Why);

public record DescribeDataset(string DatasetVersion, string Changelog, List<DescribeCase> Cases)
{
    public const string FileName = "describe-v1.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static DescribeDataset Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Datasets", FileName);
        return JsonSerializer.Deserialize<DescribeDataset>(File.ReadAllText(path), Options)
               ?? throw new InvalidOperationException($"{FileName} is empty.");
    }
}

// Local copy of the endpoint's JSON contract, on purpose (same convention as AgentRun).
public record DescribeResult(DescribeDraftBody Draft, bool IsValid, List<string> Violations,
                             string PromptVersion, AgentUsage? Usage, double ElapsedMs, string? Model = null);
public record DescribeDraftBody(string Description);
