using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// What the agent was actually shown by search_knowledge during a run, as plain text.
//
// This is the "context" that groundedness is judged against. It comes from the run itself
// (/agent/run returns every tool call with its result) rather than from a fresh search: the
// agent rephrases the question before it searches, so a second search with the original
// question could return different chunks than the model really read.
public static class RetrievedContext
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    // Local copy of the JSON contract of one retrieved chunk, on purpose.
    private record Chunk(string DocumentTitle, string Heading, string Content);

    public const string NothingRetrieved = "(The assistant retrieved no help documents for this question.)";

    public static string Render(AgentRun run)
    {
        var chunks = new List<Chunk>();

        foreach (var call in run.ToolCalls.Where(t => t.Name == "search_knowledge"))
        {
            if (string.IsNullOrWhiteSpace(call.Result)) continue;
            using var doc = JsonDocument.Parse(call.Result);
            chunks.AddRange(ChunksIn(doc.RootElement, call.Result));
        }

        // The title is kept as is: archived documents say so in it ("(ARCHIVED 2023)").
        // An answer given with nothing retrieved is ungrounded; say so instead of passing "".
        return chunks.Count == 0
            ? NothingRetrieved
            : string.Join("\n\n", chunks.Select(c => $"{c.DocumentTitle} - {c.Heading}\n{c.Content}"));
    }

    // The result reaches us wrapped the way the MCP client delivered it to the model:
    // a text block whose "text" is the JSON of the search outcome ({"status", "results": [...]}).
    // Unwrap that, but throw on a shape we don't recognise instead of judging an empty context.
    private static List<Chunk> ChunksIn(JsonElement element, string raw)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                return element.EnumerateArray().SelectMany(e => ChunksIn(e, raw)).ToList();

            case JsonValueKind.Object when Find(element, "results") is { ValueKind: JsonValueKind.Array } results:
                return results.EnumerateArray().Select(r => r.Deserialize<Chunk>(Options)!).ToList();

            case JsonValueKind.Object when Find(element, "text") is { ValueKind: JsonValueKind.String } text:
                using (var inner = JsonDocument.Parse(text.GetString()!))
                    return ChunksIn(inner.RootElement, raw);
        }
        throw new InvalidOperationException($"Unrecognised search_knowledge result: {raw}");
    }

    private static JsonElement? Find(JsonElement obj, string name) =>
        obj.EnumerateObject()
           .Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
           .Select(p => (JsonElement?)p.Value)
           .FirstOrDefault();
}
