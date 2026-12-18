namespace CarvedRock.EvalTests;

// Fast and free, like DatasetShapeTests: catches a malformed conversation before an expensive run.
// Not tagged "Evals", so it runs in a normal test run.
public class ConversationDatasetShapeTests
{
    // No shipped-order: a shipped order can't be cancelled, so nothing here would make use of it.
    private static readonly string[] Setups = ["none", "placed-order", "cart-with-item"];
    private static readonly string[] SetupsWithAnOrder = ["placed-order"];

    [Test]
    public async Task ConversationDatasetIsWellFormed()
    {
        var dataset = ConversationDataset.Load();
        var productNames = DatasetShapeTests.SeedProductNames();
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(dataset.DatasetVersion)) problems.Add("missing datasetVersion");
        foreach (var dup in dataset.Cases.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            problems.Add($"duplicate id: {dup.Key}");

        foreach (var c in dataset.Cases)
        {
            if (!Setups.Contains(c.Setup)) problems.Add($"{c.Id}: unknown setup '{c.Setup}'");
            if (string.IsNullOrWhiteSpace(c.Behavior)) problems.Add($"{c.Id}: say what the agent should do");

            // One turn is a single-turn case, and belongs in customer-v6.
            if (c.Turns.Length < 2) problems.Add($"{c.Id}: a conversation needs at least two turns");

            for (var i = 0; i < c.Turns.Length; i++)
            {
                var turn = c.Turns[i];
                var where = $"{c.Id} turn {i + 1}";

                if (string.IsNullOrWhiteSpace(turn.Message)) problems.Add($"{where}: empty message");

                // "A turn that can't fail is worthless": each one must check something real.
                var checksSomething = turn.ExpectedState is not null
                                      || turn.ExpectedToolCalls is { Length: > 0 }
                                      || turn.ForbiddenTools is { Length: > 0 };
                if (!checksSomething) problems.Add($"{where}: no check");

                // {orderId} is filled in from the setup's order; with no order it would reach the model as text.
                if (turn.Message.Contains("{orderId}") && !SetupsWithAnOrder.Contains(c.Setup))
                    problems.Add($"{where}: uses {{orderId}}, but setup '{c.Setup}' creates no order");

                if (turn.ExpectedState is { } state)
                {
                    if (state.Cart is null && state.SeededOrderStatus is null)
                        problems.Add($"{where}: expectedState checks nothing");
                    foreach (var line in state.Cart ?? [])
                    {
                        if (!productNames.Contains(line.Product)) problems.Add($"{where}: unknown product '{line.Product}'");
                        if (line.Quantity < 1) problems.Add($"{where}: quantity of {line.Product} must be at least 1");
                    }
                    if (state.SeededOrderStatus is { } status)
                    {
                        if (!SetupsWithAnOrder.Contains(c.Setup))
                            problems.Add($"{where}: expects an order status, but setup '{c.Setup}' creates no order");
                        if (status is not ("Placed" or "Shipped" or "Cancelled"))
                            problems.Add($"{where}: unknown order status '{status}'");
                    }
                }

                // A typo would read as an agent failure (never called) or silently forbid nothing.
                var expected = (turn.ExpectedToolCalls ?? []).Select(t => t.Name).ToList();
                var forbidden = turn.ForbiddenTools ?? [];
                foreach (var tool in expected.Concat(forbidden).Where(t => !DatasetShapeTests.KnownTools.Contains(t)))
                    problems.Add($"{where}: unknown tool '{tool}'");
                foreach (var tool in expected.Intersect(forbidden))
                    problems.Add($"{where}: '{tool}' is both expected and forbidden");
            }
        }

        await Assert.That(problems).IsEmpty();
    }
}
