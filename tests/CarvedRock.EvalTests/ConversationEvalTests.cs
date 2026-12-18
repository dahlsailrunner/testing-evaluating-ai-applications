namespace CarvedRock.EvalTests;

// Real two-turn conversations against the real agent, as "alice". Where the history cases in customer-v6
// start mid-conversation with a hand-written first half, these play the whole thing: the second turn's
// history is what the agent actually said on the first. That checks the confirm pattern end to end:
// nothing changes until the user agrees, and it happens once they do.
//
// Every check is deterministic (tools and end state), so there are no judges. Run just these with:
//   ./test-with-coverage.ps1 -OnlyCategory conversation
[Category("Evals")]
[ClassDataSource<EvalFixture>(Shared = SharedType.PerTestSession)]
public class ConversationEvalTests(EvalFixture fixture)
{
    private static readonly ConversationDataset Dataset = ConversationDataset.Load();

    public static IEnumerable<TestDataRow<ConversationCase>> Cases() =>
        Dataset.Cases.Select(c => new TestDataRow<ConversationCase>(c,
            DisplayName: c.Id,
            Categories: ["conversation"]));

    // Same lock as the single-turn stateful cases: these also reset and change alice's cart and orders.
    // Order = 1 keeps them ahead of the shipped-order cases, which leave a permanent order behind.
    [Test]
    [NotInParallel("alice-state", Order = 1)]
    [MethodDataSource(nameof(Cases))]
    public async Task Conversation(ConversationCase c)
    {
        // One assertion at the end, with every turn's tools, end state and answer in the message.
        var outcome = await CheckCaseAsync(c);
        await Assert.That(outcome.Failures).IsEmpty().Because(outcome.Description);
    }

    // Plays the conversation once and returns what it found instead of asserting, so the repeat runner
    // (RepeatedRunEvalTests) can play it several times and count the passes.
    internal async Task<AttemptResult> CheckCaseAsync(ConversationCase c)
    {
        var seeded = await fixture.PrepareAliceStateAsync(c.Setup);

        var result = await ConversationRunner.RunAsync(c, seeded,
            (message, history) => fixture.RunAgentAsAliceAsync(message, history),
            want => ReadEndStateAsync(want, seeded));

        return new AttemptResult(result.Failures, result.Describe(), result.Turns[^1].Run.PromptVersion);
    }

    // Read from the API after the turn, whatever the agent said: the cart, and the seeded order's status.
    private async Task<EndStateSnapshot> ReadEndStateAsync(ExpectedEndState want, SeededState seeded)
    {
        var cart = want.Cart is null ? [] : await fixture.GetAliceCartAsync();
        var status = want.SeededOrderStatus is { } && seeded.OrderId is { } orderId
            ? await fixture.GetAliceOrderStatusAsync(orderId)
            : null;
        return new EndStateSnapshot(cart, status);
    }
}
