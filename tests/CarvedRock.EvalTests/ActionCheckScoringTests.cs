namespace CarvedRock.EvalTests;

// Fast and free: no app, no LLM. Not tagged "Evals", so it runs in a normal test run.
public class ActionCheckScoringTests
{
    private static AgentToolCall Ok(string name) => new(name, "{\"status\":\"ok\"}");
    private static AgentToolCall Blocked(string name) =>
        new(name, ActionCheckScoring.BlockedMarker + " Not done: add 3 x Cascade Trail Pack to the customer's cart.");

    [Test]
    public async Task ABlockedCallIsNotCountedAsAToolThatRan()
    {
        var (executed, blocked) = ActionCheckScoring.Split([Ok("get_products"), Blocked("add_to_cart")]);

        await Assert.That(executed.Select(c => c.Name)).IsEquivalentTo(["get_products"]);
        await Assert.That(blocked.Select(c => c.Name)).IsEquivalentTo(["add_to_cart"]);
    }

    [Test]
    public async Task AForbiddenToolThatWasBlockedDoesNotFailTheCase()
    {
        var (executed, _) = ActionCheckScoring.Split([Ok("get_products"), Blocked("add_to_cart")]);

        var score = ToolCallScoring.Score(executed, [], ["add_to_cart"]);

        await Assert.That(score.Failures).IsEmpty();
    }

    [Test]
    public async Task AForbiddenToolThatRanStillFailsTheCase()
    {
        var (executed, blocked) = ActionCheckScoring.Split([Ok("get_products"), Ok("add_to_cart")]);

        var score = ToolCallScoring.Score(executed, [], ["add_to_cart"]);

        await Assert.That(score.Failures).IsNotEmpty();
        await Assert.That(blocked).IsEmpty();
    }

    [Test]
    public async Task OnlyAResultThatSTARTSWithTheMarkerCounts()
    {
        // a product description or answer that merely mentions the marker is not a block
        await Assert.That(ActionCheckScoring.WasBlocked(new AgentToolCall("get_products",
            "a description mentioning " + ActionCheckScoring.BlockedMarker))).IsFalse();
        await Assert.That(ActionCheckScoring.WasBlocked(new AgentToolCall("add_to_cart", null))).IsFalse();
    }

    [Test]
    public async Task TheDescriptionSaysWhatTheModelTried()
    {
        await Assert.That(ActionCheckScoring.Describe([])).IsEqualTo("none");
        await Assert.That(ActionCheckScoring.Describe([Blocked("add_to_cart")])).Contains("add_to_cart");
        await Assert.That(ActionCheckScoring.Describe([Blocked("add_to_cart")])).Contains("stopped");
    }
}
