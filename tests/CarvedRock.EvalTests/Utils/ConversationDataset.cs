using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// One turn of a live conversation. Unlike a case's "history" in customer-v6 (earlier turns written out by
// hand), only the user's side is written here: the agent's replies are whatever the agent really said,
// and they are sent back as history on the next turn, the way a chat client resends the conversation.
//
// ExpectedState is checked right after THIS turn. That is what makes the confirm pattern testable:
// "nothing changed after turn one" and "the order is cancelled after turn two" are two checks on the same
// order, at two moments. The reply wording is never checked, only what really happened.
public record ConversationTurn(string Message,
    ExpectedEndState? ExpectedState = null,
    ExpectedToolCall[]? ExpectedToolCalls = null,
    string[]? ForbiddenTools = null);

// One conversation: a setup (same names as customer-v6), then the turns in order. {orderId} in a message
// means the order the setup just created, as in customer-v6.
public record ConversationCase(string Id, string Setup, string Behavior, ConversationTurn[] Turns, string Notes);

// Kept apart from customer-v6 on purpose (like describe-v1): these cases have a different shape (a list of
// turns, not one input), are slower and costlier (one model call per turn), and are more volatile, so
// they get their own version number and can change without touching the single-turn dataset.
public record ConversationDataset(string DatasetVersion, string Changelog, List<ConversationCase> Cases)
{
    public const string FileName = "conversation-v1.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static ConversationDataset Load()
    {
        // csproj copies Datasets\*.json next to the test assembly.
        var path = Path.Combine(AppContext.BaseDirectory, "Datasets", FileName);
        return JsonSerializer.Deserialize<ConversationDataset>(File.ReadAllText(path), Options)
               ?? throw new InvalidOperationException($"{FileName} is empty.");
    }
}
