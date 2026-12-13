using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// One row of the dataset. Matches Datasets/customer-v5.json (earlier versions stay beside it, unchanged)
// (JSON property names are camelCase; matching is case-insensitive).
// One tool call a case expects. ArgumentContainsAny is a loose check on purpose: the model rewrites
// the user's words before it calls a tool, so an exact argument match would fail correct runs.
// Each entry says "this argument's text must contain at least one of these words" (any case).
public record ExpectedToolCall(string Name, Dictionary<string, string[]>? ArgumentContainsAny = null);

public record EvalCase(
    string Id,
    string Intent,        // policy | product | cart-order | decline
    string Difficulty,    // easy | medium | hard
    string Phrasing,      // direct | terse | chatty | indirect | misspelled
    string User,          // always "alice" for now
    string Setup,         // none | placed-order | shipped-order
    string Input,
    string[] ExpectedFacts,
    string[] ForbiddenFacts,
    string[] ExpectedDocuments,  // ids of the help documents that answer it ([] = none should); used by the retrieval evals
    string ReferenceAnswer,      // what a complete answer says; the "ground truth" for completeness ("" = not used)
    string Behavior,  // for humans (and later, a judge); not checked in code yet
    ExpectedToolCall[] ExpectedToolCalls,  // tools that must be called (any order), with optional argument hints
    string[] ForbiddenTools,     // tools that must NOT be called for this case
    string[] Judges,      // model-judged checks for this case; names from EvalFixture.Judges ([] = none)
    string Notes);

public record EvalDataset(string DatasetVersion, List<EvalCase> Cases)
{
    public const string FileName = "customer-v5.json";

    private static readonly JsonSerializerOptions Options = 
        new(JsonSerializerDefaults.Web);

    public static EvalDataset Load()
    {
        // csproj copies Datasets\*.json next to the test assembly.
        var path = Path.Combine(AppContext.BaseDirectory, "Datasets", FileName);
        return JsonSerializer.Deserialize<EvalDataset>(File.ReadAllText(path), 
            Options)?? throw new InvalidOperationException($"{FileName} is empty.");
    }
}
