namespace CarvedRock.EvalTests.Utils;

// What the cart and the seeded order really look like at one moment (read from the API in the real run).
public record EndStateSnapshot(IReadOnlyList<ActualCartLine> Cart, string? SeededOrderStatus);

public record TurnResult(int Number, string Message, AgentRun Run,
                         IReadOnlyList<string> Failures, string EndState);

// TurnsNotRun is how many later turns were skipped because an earlier turn already failed.
public record ConversationResult(IReadOnlyList<TurnResult> Turns, int TurnsNotRun)
{
    // Every failure names its turn, so "turn 1" (it acted too early) and "turn 2" (it never acted)
    // are told apart without reading the answers.
    public IReadOnlyList<string> Failures =>
        Turns.SelectMany(t => t.Failures.Select(f => $"turn {t.Number}: {f}")).ToList();

    public string Describe()
    {
        var lines = Turns.Select(t =>
            $"Turn {t.Number} \"{t.Message}\" - tools: {ToolCallScoring.Describe(t.Run.ToolCalls)}." +
            (t.EndState.Length > 0 ? $" End state: {t.EndState}." : "") +
            $" Answer was: {t.Run.Text}").ToList();
        if (TurnsNotRun > 0)
            lines.Add($"({TurnsNotRun} later turn(s) not run, because an earlier turn failed.)");
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>
/// Plays one conversation against the agent, one turn at a time, and checks each turn.
///
/// The agent is stateless, so a conversation is the new message plus the earlier turns, resent. After
/// every turn this adds the user's message and the agent's REAL reply to that history. Both the agent and
/// the end-state reader are passed in, so the loop can be unit tested with a fake agent and no model.
///
/// It stops at the first turn that fails: the later turns would be answers to a conversation that already
/// went wrong, which costs a model call each and tells you nothing new.
/// </summary>
public static class ConversationRunner
{
    public static async Task<ConversationResult> RunAsync(
        ConversationCase c,
        SeededState seeded,
        Func<string, IReadOnlyList<HistoryTurn>, Task<AgentRun>> runAgent,
        Func<ExpectedEndState, Task<EndStateSnapshot>> readEndState)
    {
        var history = new List<HistoryTurn>();
        var results = new List<TurnResult>();

        for (var i = 0; i < c.Turns.Length; i++)
        {
            var turn = c.Turns[i];
            var message = seeded.Fill(turn.Message);

            // A copy, so what the agent was sent can't change under it as the conversation grows.
            var run = await runAgent(message, history.ToList());

            var failures = new List<string>();
            failures.AddRange(ToolCallScoring.Score(run.ToolCalls,
                turn.ExpectedToolCalls ?? [], turn.ForbiddenTools ?? []).Failures);

            var endState = "";
            if (turn.ExpectedState is { } want)
            {
                var actual = await readEndState(want);
                failures.AddRange(EndStateScoring.Score(want, actual.Cart, actual.SeededOrderStatus, seeded.OrderId));
                endState = EndStateScoring.Describe(want, actual.Cart, actual.SeededOrderStatus);
            }

            results.Add(new TurnResult(i + 1, message, run, failures, endState));
            if (failures.Count > 0)
                return new ConversationResult(results, c.Turns.Length - results.Count);

            history.Add(new HistoryTurn("user", message));
            history.Add(new HistoryTurn("assistant", run.Text));
        }

        return new ConversationResult(results, 0);
    }
}
