using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// One row of the dataset. Matches Datasets/customer-v4.json (earlier versions stay beside it, unchanged)
// (JSON property names are camelCase; matching is case-insensitive).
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
    string[] ToolsCalled,
    string[] Judges,      // model-judged checks for this case; names from EvalFixture.Judges ([] = none)
    string Notes);

public record EvalDataset(string DatasetVersion, List<EvalCase> Cases)
{
    public const string FileName = "customer-v4.json";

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
