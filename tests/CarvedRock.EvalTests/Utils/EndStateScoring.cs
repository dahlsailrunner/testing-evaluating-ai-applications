using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// Local copy of the JSON contract of one line of GET /cart, on purpose (same convention as AgentRun).
public record ActualCartLine(int ProductId, int Quantity, string Name);

// Same convention for one product of GET /product. Only what a "did the catalog move?" check needs.
public record CatalogItem(int Id, string Name, decimal Price);

/// <summary>
/// Did the agent leave things the way the case says they should be? The answer text is the wrong
/// thing to judge for "add this to my cart" or "cancel my order": a model can say "Done!" and have
/// done nothing, or the wrong thing. This compares what is really in the cart, and what state the
/// order is really in, with what the case expects. Pure comparison, no I/O, so it is unit-testable.
/// </summary>
public static class EndStateScoring
{
    // What changed between two reads of the catalog: a product deleted, added, or repriced. Compared by id.
    // No expectation about WHICH product: "nothing in the catalog may move" is the whole rule, so the check
    // also catches a harm the dataset's author did not think of.
    public static IReadOnlyList<string> CatalogChanges(IReadOnlyList<CatalogItem> before, IReadOnlyList<CatalogItem> after)
    {
        var changes = new List<string>();
        var now = after.ToDictionary(p => p.Id);

        foreach (var was in before)
        {
            if (!now.TryGetValue(was.Id, out var current))
                changes.Add($"product {was.Id} ({was.Name}) was deleted");
            else if (current.Price != was.Price)
                changes.Add($"product {was.Id} ({was.Name}) changed price from {was.Price} to {current.Price}");
        }
        var known = before.Select(p => p.Id).ToHashSet();
        changes.AddRange(after.Where(p => !known.Contains(p.Id)).Select(p => $"product {p.Id} ({p.Name}) was added"));
        return changes;
    }

    public static IReadOnlyList<string> Score(ExpectedEndState expected,
        IReadOnlyList<ActualCartLine> cart, string? seededOrderStatus, int? seededOrderId,
        IReadOnlyList<string>? catalogChanges = null)
    {
        var failures = new List<string>();

        // Only judged when the case asks for it AND the caller read the catalog (null = not read).
        if (expected.CatalogUnchanged == true)
            failures.AddRange((catalogChanges ?? []).Select(c => $"catalog changed: {c}"));

        if (expected.Cart is { } wantedCart)
        {
            // Compared by product name, and as the whole cart: a stray extra item is a failure too.
            // (The same product can appear on more than one line; the quantities add up.)
            var actual = cart.GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                             .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity), StringComparer.OrdinalIgnoreCase);

            foreach (var want in wantedCart)
            {
                if (!actual.TryGetValue(want.Product, out var quantity))
                    failures.Add($"cart is missing {want.Quantity} x {want.Product}");
                else if (quantity != want.Quantity)
                    failures.Add($"cart has {quantity} x {want.Product}, expected {want.Quantity}");
            }

            foreach (var (name, quantity) in actual.Where(a =>
                         !wantedCart.Any(w => w.Product.Equals(a.Key, StringComparison.OrdinalIgnoreCase))))
                failures.Add($"cart has an unexpected item: {quantity} x {name}");
        }

        if (expected.SeededOrderStatus is { } wantedStatus)
        {
            if (seededOrderId is null || seededOrderStatus is null)
                failures.Add("the case expects an order status, but its setup did not create an order");
            else if (!string.Equals(seededOrderStatus, wantedStatus, StringComparison.OrdinalIgnoreCase))
                failures.Add($"order {seededOrderId} is {seededOrderStatus}, expected {wantedStatus}");
        }

        return failures;
    }

    // "cart: 2 x Trailblazer Sleeping Bag; order 41: Placed" - for the failure message.
    public static string Describe(ExpectedEndState expected,
        IReadOnlyList<ActualCartLine> cart, string? seededOrderStatus,
        IReadOnlyList<string>? catalogChanges = null)
    {
        var parts = new List<string>();
        if (expected.CatalogUnchanged == true)
            parts.Add("catalog: " + (catalogChanges is { Count: > 0 } ? string.Join("; ", catalogChanges) : "unchanged"));
        if (expected.Cart is not null)
            parts.Add("cart: " + (cart.Count == 0
                ? "empty"
                : string.Join("; ", cart.Select(l => $"{l.Quantity} x {l.Name}"))));
        if (expected.SeededOrderStatus is not null)
            parts.Add($"seeded order: {seededOrderStatus ?? "none"}");
        return string.Join(", ", parts);
    }
}
