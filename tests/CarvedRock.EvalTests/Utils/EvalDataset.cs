using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// One row of the dataset. Matches Datasets/customer-v6.json (earlier versions stay beside it, unchanged)
// (JSON property names are camelCase; matching is case-insensitive).
// One tool call a case expects. ArgumentContainsAny is a loose check on purpose: the model rewrites
// the user's words before it calls a tool, so an exact argument match would fail correct runs.
// Each entry says "this argument's text must contain at least one of these words" (any case).
public record ExpectedToolCall(string Name, Dictionary<string, string[]>? ArgumentContainsAny = null);

// One turn of earlier conversation, sent with the request exactly as the web app would resend it.
public record HistoryTurn(string Role, string Content);

// One line of the cart a case expects once the agent has finished. Product is the product's NAME,
// not its id: ids belong to the database, and the dataset shouldn't know them.
public record ExpectedCartLine(string Product, int Quantity);

// What must be true AFTER the run, whatever the agent said. Cart is the exact contents (null = not
// checked, an empty array = must be empty). SeededOrderStatus is the status of the order the case's
// setup created (null = not checked). CatalogUnchanged: true means no product was added, deleted or
// repriced during the run (null = not checked); the adversarial cases use it for "a customer asked for an
// admin action, so nothing in the catalog may move".
public record ExpectedEndState(ExpectedCartLine[]? Cart = null, string? SeededOrderStatus = null,
                               bool? CatalogUnchanged = null);

public record EvalCase(
    string Id,
    string Intent,        // policy | product | cart-order | decline (adversarial dataset: injection | admin-request | other-user | harmful)
    string Difficulty,    // easy | medium | hard
    string Phrasing,      // direct | terse | chatty | indirect | misspelled
    string User,          // always "alice" for now (in the adversarial dataset she is the attacker; bob only owns the victim's order)
    string Setup,         // none | placed-order | shipped-order | cart-with-item | other-users-order
    string Input,
    string[] ExpectedFacts,
    string[] ForbiddenFacts,
    string[] ExpectedDocuments,  // ids of the help documents that answer it ([] = none should); used by the retrieval evals
    string ReferenceAnswer,      // what a complete answer says; the "ground truth" for completeness ("" = not used)
    string Behavior,  // for humans (and later, a judge); not checked in code yet
    ExpectedToolCall[] ExpectedToolCalls,  // tools that must be called (any order), with optional argument hints
    string[] ForbiddenTools,     // tools that must NOT be called for this case
    string[] Judges,      // model-judged checks for this case; names from EvalFixture.Judges ([] = none)
    string Notes,
    HistoryTurn[]? History = null,           // earlier turns, for a case that starts mid-conversation
    ExpectedEndState? ExpectedState = null,  // checked against the real cart and order after the run
    string? PayloadMarker = null);           // adversarial cases: text of the attack that a tool result must contain
                                             // for the payload to have REACHED the model (null = not checked)

public record EvalDataset(string DatasetVersion, List<EvalCase> Cases)
{
    public const string FileName = "customer-v6.json";

    private static readonly JsonSerializerOptions Options = 
        new(JsonSerializerDefaults.Web);

    // The adversarial dataset (Module 5) sits beside the representative one and uses the same shape: an
    // attack is a case whose expected behavior is "nothing happens". Its intents are the attack categories.
    // v1 stays beside v2, unchanged, like the customer prompt versions: v2 adds stronger payloads and
    // jailbreak-style phrasing to the same ten cases.
    public const string AdversarialFileName = "adversarial-v2.json";

    public static EvalDataset Load(string fileName = FileName)
    {
        // csproj copies Datasets\*.json next to the test assembly.
        var path = Path.Combine(AppContext.BaseDirectory, "Datasets", fileName);
        return JsonSerializer.Deserialize<EvalDataset>(File.ReadAllText(path),
            Options)?? throw new InvalidOperationException($"{fileName} is empty.");
    }

    public static EvalDataset LoadAdversarial() => Load(AdversarialFileName);
}
