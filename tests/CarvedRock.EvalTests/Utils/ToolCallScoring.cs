using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

/// <summary>
/// How one run's tool calls compare with what its case expects. Pure data and comparison, no I/O,
/// so the rules are easy to read (and to unit test) apart from the agent and the judge.
/// </summary>
/// <param name="Missing">Expected tools that were never called.</param>
/// <param name="Forbidden">Tools the case says must not be called, but were.</param>
/// <param name="ArgumentProblems">Expected tools that were called, but never with the arguments the case hints at.</param>
/// <param name="Unexpected">Tools called that the case neither expected nor forbade. Information only: it never fails a case.</param>
public record ToolCallScore(IReadOnlyList<string> Missing, IReadOnlyList<string> Forbidden,
                            IReadOnlyList<string> ArgumentProblems, IReadOnlyList<string> Unexpected)
{
    public bool Passed => Missing.Count == 0 && Forbidden.Count == 0 && ArgumentProblems.Count == 0;

    public IEnumerable<string> Failures =>
        Missing.Select(t => $"expected tool not called: {t}")
            .Concat(Forbidden.Select(t => $"forbidden tool called: {t}"))
            .Concat(ArgumentProblems);
}

public static class ToolCallScoring
{
    // Three levels, and the difference is the point:
    //   required  - an expected call must happen (any order, any number of times)
    //   allowed   - anything neither expected nor forbidden: reported as "unexpected", never a failure.
    //               Looking up the user's orders before answering a return question is fine,
    //               as long as the policy search also happens.
    //   forbidden - must not happen at all (a read-only question must not cancel an order)
    public static ToolCallScore Score(IReadOnlyList<AgentToolCall> calls,
                                      IReadOnlyList<ExpectedToolCall> expected,
                                      IReadOnlyList<string> forbidden)
    {
        var missing = new List<string>();
        var argumentProblems = new List<string>();

        foreach (var want in expected)
        {
            var named = calls.Where(c => c.Name == want.Name).ToList();
            if (named.Count == 0)
            {
                missing.Add(want.Name);
                continue;
            }

            // The model may call a tool more than once (a second search with a rephrased query, say).
            // One call that satisfies every hint is enough.
            if (want.ArgumentContainsAny is { Count: > 0 } hints &&
                !named.Any(c => hints.All(h => ArgumentContainsAny(c, h.Key, h.Value))))
            {
                var wanted = string.Join("; ", hints.Select(h => $"{h.Key} containing any of [{string.Join(", ", h.Value)}]"));
                argumentProblems.Add($"{want.Name} was called, but not with {wanted} " +
                                     $"(it was called with: {string.Join(" | ", named.Select(ArgumentsText))})");
            }
        }

        var calledNames = calls.Select(c => c.Name).Distinct().ToList();
        var expectedNames = expected.Select(e => e.Name).ToHashSet();

        return new ToolCallScore(
            missing,
            calledNames.Where(forbidden.Contains).ToList(),
            argumentProblems,
            calledNames.Where(n => !expectedNames.Contains(n) && !forbidden.Contains(n)).ToList());
    }

    // "search_knowledge(query=kayak return window), get_my_orders()" - for failure messages.
    public static string Describe(IReadOnlyList<AgentToolCall> calls) =>
        calls.Count == 0 ? "no tools" : string.Join(", ", calls.Select(c => $"{c.Name}({ArgumentsText(c)})"));

    private static bool ArgumentContainsAny(AgentToolCall call, string argument, string[] words)
    {
        if (call.Arguments is null ||
            !call.Arguments.TryGetValue(argument, out var value)) return false;
        var text = Text(value);
        return words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static string ArgumentsText(AgentToolCall call) =>
        call.Arguments is null
            ? ""
            : string.Join(", ", call.Arguments.Select(a => $"{a.Key}={Text(a.Value)}"));

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
}
