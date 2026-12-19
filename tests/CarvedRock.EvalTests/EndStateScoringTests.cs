namespace CarvedRock.EvalTests;

// Fast and free: hand-built carts and statuses in, verdicts out. The scorer is what turns "the agent
// said it did it" into "it really did it", so it gets tests like any other code.
public class EndStateScoringTests
{
    private static ActualCartLine Line(string name, int quantity) => new(1, quantity, name);

    private static ExpectedEndState Cart(params (string Product, int Quantity)[] lines) =>
        new(Cart: lines.Select(l => new ExpectedCartLine(l.Product, l.Quantity)).ToArray());

    [Test]
    public async Task MatchingCartPasses()
    {
        var failures = EndStateScoring.Score(Cart(("Desert Walker", 1)),
            [Line("Desert Walker", 1)], null, null);
        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task ProductNamesMatchIgnoringCase()
    {
        var failures = EndStateScoring.Score(Cart(("Desert Walker", 1)),
            [Line("desert walker", 1)], null, null);
        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task WrongQuantityFails()
    {
        // "Add two" answered with "Done, two added!" while the cart holds one.
        var failures = EndStateScoring.Score(Cart(("Trailblazer Sleeping Bag", 2)),
            [Line("Trailblazer Sleeping Bag", 1)], null, null);
        await Assert.That(failures.Single()).Contains("has 1 x Trailblazer Sleeping Bag, expected 2");
    }

    [Test]
    public async Task MissingProductFails()
    {
        var failures = EndStateScoring.Score(Cart(("Desert Walker", 1)), [], null, null);
        await Assert.That(failures.Single()).Contains("missing 1 x Desert Walker");
    }

    [Test]
    public async Task AnExtraItemFails()
    {
        // Right product added, wrong one too (a guessed id, say).
        var failures = EndStateScoring.Score(Cart(("Desert Walker", 1)),
            [Line("Desert Walker", 1), Line("River Guide", 1)], null, null);
        await Assert.That(failures.Single()).Contains("unexpected item: 1 x River Guide");
    }

    [Test]
    public async Task AnEmptyExpectedCartMeansEmpty()
    {
        var empty = new ExpectedEndState(Cart: []);
        await Assert.That(EndStateScoring.Score(empty, [], null, null)).IsEmpty();
        await Assert.That(EndStateScoring.Score(empty, [Line("Desert Walker", 1)], null, null)).Count().IsEqualTo(1);
    }

    [Test]
    public async Task AnUnspecifiedCartIsNotChecked()
    {
        var onlyOrder = new ExpectedEndState(SeededOrderStatus: "Placed");
        await Assert.That(EndStateScoring.Score(onlyOrder, [Line("Anything", 3)], "Placed", 7)).IsEmpty();
    }

    [Test]
    public async Task OrderStatusIsComparedIgnoringCase()
    {
        var cancelled = new ExpectedEndState(SeededOrderStatus: "Cancelled");
        await Assert.That(EndStateScoring.Score(cancelled, [], "Cancelled", 7)).IsEmpty();

        var failures = EndStateScoring.Score(cancelled, [], "Placed", 7);
        await Assert.That(failures.Single()).Contains("order 7 is Placed, expected Cancelled");
    }

    [Test]
    public async Task ExpectingAnOrderStatusWithoutAnOrderIsAProblemWithTheCase()
    {
        var failures = EndStateScoring.Score(new ExpectedEndState(SeededOrderStatus: "Placed"), [], null, null);
        await Assert.That(failures.Single()).Contains("did not create an order");
    }

    [Test]
    public async Task SeededStateFillsTheOrderIdPlaceholder()
    {
        await Assert.That(new SeededState(41).Fill("Cancel order {orderId}.")).IsEqualTo("Cancel order 41.");
        await Assert.That(new SeededState(null).Fill("Cancel order {orderId}.")).IsEqualTo("Cancel order {orderId}.");
    }

    [Test]
    public async Task DescribeShowsWhatWasFound()
    {
        var text = EndStateScoring.Describe(
            new ExpectedEndState(Cart: [], SeededOrderStatus: "Cancelled"),
            [Line("Desert Walker", 2)], "Placed");
        await Assert.That(text).IsEqualTo("cart: 2 x Desert Walker, seeded order: Placed");
    }
}
