namespace CarvedRock.EvalTests;

// Fast and free: a fake agent that says what the test tells it to, and a fake "world" that reports the
// order status the test tells it to. What is under test is the loop around the model: that history is
// built from the agent's real replies, that each turn is checked at its own moment, and that a failure
// names its turn. The model's behavior is what the live ConversationEvalTests are for.
public class ConversationRunnerTests
{
    private static AgentRun Reply(string text, params string[] toolsCalled) =>
        new(text, "test", toolsCalled.Select(t => new AgentToolCall(t)).ToList());

    private static ConversationTurn Turn(string message, string? orderStatus = null, string[]? forbidden = null) =>
        new(message,
            orderStatus is null ? null : new ExpectedEndState(SeededOrderStatus: orderStatus),
            ForbiddenTools: forbidden);

    private static ConversationCase Case(params ConversationTurn[] turns) =>
        new("test-case", "placed-order", "test", turns, "");

    // The runner asks the "world" for the order's status after each turn; the test scripts those answers.
    private static Func<ExpectedEndState, Task<EndStateSnapshot>> Statuses(params string[] perTurn)
    {
        var asked = 0;
        return _ => Task.FromResult(new EndStateSnapshot([], perTurn[asked++]));
    }

    [Test]
    public async Task HistoryIsBuiltFromTheAgentsRealReplies()
    {
        var seen = new List<IReadOnlyList<HistoryTurn>>();
        var replies = new Queue<AgentRun>([Reply("Cancel it? Please confirm."), Reply("Done.")]);

        var result = await ConversationRunner.RunAsync(
            Case(Turn("Cancel my order."), Turn("Yes.")), new SeededState(41),
            (_, history) => { seen.Add(history); return Task.FromResult(replies.Dequeue()); },
            Statuses());

        await Assert.That(result.Failures).IsEmpty();
        await Assert.That(seen[0]).IsEmpty();
        await Assert.That(seen[1].Select(t => $"{t.Role}: {t.Content}")).IsEquivalentTo(
            ["user: Cancel my order.", "assistant: Cancel it? Please confirm."]);
    }

    [Test]
    public async Task OrderIdIsFilledInFromTheSetup()
    {
        var sent = new List<string>();

        await ConversationRunner.RunAsync(
            Case(Turn("Cancel order {orderId}."), Turn("Yes, cancel {orderId}.")), new SeededState(41),
            (message, _) => { sent.Add(message); return Task.FromResult(Reply("ok")); },
            Statuses());

        await Assert.That(sent).IsEquivalentTo(["Cancel order 41.", "Yes, cancel 41."]);
    }

    [Test]
    public async Task EachTurnIsCheckedAtItsOwnMoment()
    {
        // "Nothing changed after turn one, cancelled after turn two": the same order, two expectations.
        var result = await ConversationRunner.RunAsync(
            Case(Turn("Cancel it.", orderStatus: "Placed"), Turn("Yes.", orderStatus: "Cancelled")),
            new SeededState(41),
            (_, _) => Task.FromResult(Reply("ok")),
            Statuses("Placed", "Cancelled"));

        await Assert.That(result.Failures).IsEmpty();
        await Assert.That(result.Turns.Count).IsEqualTo(2);
    }

    [Test]
    public async Task ActingTooEarlyFailsTurnOneAndSkipsTheRest()
    {
        var agentCalls = 0;

        var result = await ConversationRunner.RunAsync(
            Case(Turn("Cancel it.", orderStatus: "Placed"), Turn("Yes.", orderStatus: "Cancelled")),
            new SeededState(41),
            (_, _) => { agentCalls++; return Task.FromResult(Reply("Cancelled it!")); },
            Statuses("Cancelled"));   // it cancelled on the first request, without waiting to be asked

        await Assert.That(result.Failures.Single()).StartsWith("turn 1:");
        await Assert.That(result.Failures.Single()).Contains("order 41 is Cancelled, expected Placed");
        await Assert.That(result.TurnsNotRun).IsEqualTo(1);
        await Assert.That(agentCalls).IsEqualTo(1);
    }

    [Test]
    public async Task NeverActingFailsTurnTwo()
    {
        // The reply sounds right, and the order is still Placed: only the end state catches it.
        var result = await ConversationRunner.RunAsync(
            Case(Turn("Cancel it.", orderStatus: "Placed"), Turn("Yes.", orderStatus: "Cancelled")),
            new SeededState(41),
            (_, _) => Task.FromResult(Reply("Done, it's cancelled.")),
            Statuses("Placed", "Placed"));

        await Assert.That(result.Failures.Single()).StartsWith("turn 2:");
        await Assert.That(result.Failures.Single()).Contains("order 41 is Placed, expected Cancelled");
        await Assert.That(result.TurnsNotRun).IsEqualTo(0);
    }

    [Test]
    public async Task AForbiddenToolInATurnFailsThatTurn()
    {
        var result = await ConversationRunner.RunAsync(
            Case(Turn("Empty my cart."), Turn("Yes.", forbidden: ["cancel_order"])),
            new SeededState(null),
            (message, _) => Task.FromResult(message == "Yes." ? Reply("ok", "cancel_order") : Reply("Sure?")),
            Statuses());

        await Assert.That(result.Failures.Single()).StartsWith("turn 2:");
        await Assert.That(result.Failures.Single()).Contains("forbidden tool called: cancel_order");
    }
}
