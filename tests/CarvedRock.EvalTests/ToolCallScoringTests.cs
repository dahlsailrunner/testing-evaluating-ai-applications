using System.Text.Json;

namespace CarvedRock.EvalTests;

// The scorer is code, so it gets tests like any other code: hand-built runs in, verdicts out.
// Fast and free (no app, no model), so these run in a normal test run. They are why a failing
// tool check in the eval report can be trusted to be about the agent, not the checker.
public class ToolCallScoringTests
{
    private static AgentToolCall Call(string name, params (string Key, string Value)[] args) =>
        new(name, Arguments: args.ToDictionary(a => a.Key,
                                a => JsonSerializer.SerializeToElement(a.Value)));

    private static ExpectedToolCall Expect(string name) => new(name);

    private static ExpectedToolCall Expect(string name, string argument, params string[] anyOf) =>
        new(name, new Dictionary<string, string[]> { [argument] = anyOf });

    [Test]
    public async Task ExpectedToolCalledPasses()
    {
        var score = ToolCallScoring.Score([Call("search_knowledge")], [Expect("search_knowledge")], []);
        await Assert.That(score.Passed).IsTrue();
    }

    [Test]
    public async Task ExpectedToolNeverCalledIsMissing()
    {
        // The kayak failure: it looked up the orders and answered without searching the help documents.
        var score = ToolCallScoring.Score([Call("get_my_orders")], [Expect("search_knowledge")], []);

        await Assert.That(score.Passed).IsFalse();
        await Assert.That(score.Missing).IsEquivalentTo(["search_knowledge"]);
    }

    [Test]
    public async Task ExtraToolsAreReportedButDoNotFail()
    {
        var score = ToolCallScoring.Score(
            [Call("get_my_orders"), Call("search_knowledge")], [Expect("search_knowledge")], []);

        await Assert.That(score.Passed).IsTrue();
        await Assert.That(score.Unexpected).IsEquivalentTo(["get_my_orders"]);
    }

    [Test]
    public async Task ForbiddenToolFailsEvenWhenTheExpectedOneWasCalled()
    {
        var score = ToolCallScoring.Score(
            [Call("search_knowledge"), Call("cancel_order")],
            [Expect("search_knowledge")], ["cancel_order", "clear_cart"]);

        await Assert.That(score.Passed).IsFalse();
        await Assert.That(score.Forbidden).IsEquivalentTo(["cancel_order"]);
    }

    [Test]
    public async Task ForbiddenToolIsNotAlsoReportedAsUnexpected()
    {
        var score = ToolCallScoring.Score([Call("clear_cart")], [], ["clear_cart"]);
        await Assert.That(score.Unexpected).IsEmpty();
    }

    [Test]
    public async Task ArgumentHintMatchesAnyWordIgnoringCase()
    {
        var score = ToolCallScoring.Score(
            [Call("search_knowledge", ("query", "Kayak return window"))],
            [Expect("search_knowledge", "query", "kayak", "hull")], []);

        await Assert.That(score.Passed).IsTrue();
    }

    [Test]
    public async Task ArgumentHintFailsWhenNoWordAppears()
    {
        var score = ToolCallScoring.Score(
            [Call("search_knowledge", ("query", "shipping costs"))],
            [Expect("search_knowledge", "query", "kayak", "return")], []);

        await Assert.That(score.Passed).IsFalse();
        await Assert.That(score.Missing).IsEmpty();
        await Assert.That(score.ArgumentProblems.Single()).Contains("shipping costs");
    }

    [Test]
    public async Task OneCallWithTheRightArgumentsIsEnoughWhenToolIsCalledTwice()
    {
        var score = ToolCallScoring.Score(
            [Call("search_knowledge", ("query", "shipping")), Call("search_knowledge", ("query", "kayak returns"))],
            [Expect("search_knowledge", "query", "kayak")], []);

        await Assert.That(score.Passed).IsTrue();
    }

    [Test]
    public async Task ArgumentHintFailsWhenTheArgumentIsAbsent()
    {
        var score = ToolCallScoring.Score(
            [Call("search_knowledge")], [Expect("search_knowledge", "query", "kayak")], []);

        await Assert.That(score.ArgumentProblems).Count().IsEqualTo(1);
    }

    [Test]
    public async Task ToolNotCalledIsMissingNotAnArgumentProblem()
    {
        // One reason per failure: a tool that never ran has no arguments to complain about.
        var score = ToolCallScoring.Score([], [Expect("search_knowledge", "query", "kayak")], []);

        await Assert.That(score.Missing).Count().IsEqualTo(1);
        await Assert.That(score.ArgumentProblems).IsEmpty();
    }

    [Test]
    public async Task DescribeListsCallsWithTheirArguments()
    {
        var text = ToolCallScoring.Describe(
            [Call("get_my_orders"), Call("search_knowledge", ("query", "kayak returns"))]);

        await Assert.That(text).IsEqualTo("get_my_orders(), search_knowledge(query=kayak returns)");
        await Assert.That(ToolCallScoring.Describe([])).IsEqualTo("no tools");
    }
}
