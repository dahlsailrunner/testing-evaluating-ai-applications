namespace CarvedRock.EvalTests;

// Fast and free: no app, no LLM. Catches a malformed dataset before an expensive 
// run.
// Not tagged "Evals", so it runs in a normal test run.
public class DatasetShapeTests
{
    private static readonly string[] Intents = ["policy", "product", "cart-order", "decline"];
    private static readonly string[] Difficulties = ["easy", "medium", "hard"];
    private static readonly string[] Setups = ["none", "placed-order", "shipped-order", "cart-with-item"];
    private static readonly string[] SetupsWithAnOrder = ["placed-order", "shipped-order"];

    // Every tool the customer agent can see. A typo in expectedToolCalls or forbiddenTools would read
    // as an agent failure (an expected tool "never called") or silently forbid nothing, so check the names.
    // Update this list when a tool is added to CarvedRock.Mcp.
    internal static readonly string[] KnownTools =
    [
        "get_products", "get_single_product", "search_knowledge", "add_to_cart", "clear_cart",
        "get_my_orders", "get_order", "cancel_order", "delete_product", "set_product_price"
    ];

    [Test]
    public async Task DatasetIsWellFormed()
    {
        var dataset = EvalDataset.Load();
        var problems = new List<string>();
        var documentIds = CarvedRock.Domain.KnowledgeCorpus.Load().Select(d => d.Id).ToHashSet();
        var productNames = SeedProductNames();

        if (string.IsNullOrWhiteSpace(dataset.DatasetVersion)) problems.Add("missing datasetVersion");
        foreach (var dup in dataset.Cases.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            problems.Add($"duplicate id: {dup.Key}");

        foreach (var c in dataset.Cases)
        {
            if (!Intents.Contains(c.Intent)) problems.Add($"{c.Id}: unknown intent '{c.Intent}'");
            if (!Difficulties.Contains(c.Difficulty)) problems.Add($"{c.Id}: unknown difficulty '{c.Difficulty}'");
            if (!Setups.Contains(c.Setup)) problems.Add($"{c.Id}: unknown setup '{c.Setup}'");
            if (c.User != "alice") problems.Add($"{c.Id}: user must be alice");
            if (string.IsNullOrWhiteSpace(c.Input)) problems.Add($"{c.Id}: empty input");

            // End-state checks read the cart and the order of the one user whose state the setup resets,
            // and only cart-order cases get a setup, so nothing else may ask for them.
            foreach (var turn in c.History ?? [])
                if (turn.Role is not ("user" or "assistant"))
                    problems.Add($"{c.Id}: history role must be user or assistant, not '{turn.Role}'");

            if (c.ExpectedState is { } state)
            {
                if (c.Intent != "cart-order")
                    problems.Add($"{c.Id}: only cart-order cases are reset and seeded, so only they can have expectedState");
                if (state.Cart is null && state.SeededOrderStatus is null)
                    problems.Add($"{c.Id}: expectedState checks nothing");
                foreach (var line in state.Cart ?? [])
                {
                    if (!productNames.Contains(line.Product)) problems.Add($"{c.Id}: unknown product '{line.Product}' in expectedState");
                    if (line.Quantity < 1) problems.Add($"{c.Id}: expected quantity of {line.Product} must be at least 1");
                }
                // The status is of the order the setup created; without one there is nothing to look up.
                if (state.SeededOrderStatus is { } status)
                {
                    if (!SetupsWithAnOrder.Contains(c.Setup))
                        problems.Add($"{c.Id}: expects an order status, but setup '{c.Setup}' creates no order");
                    if (status is not ("Placed" or "Shipped" or "Cancelled"))
                        problems.Add($"{c.Id}: unknown order status '{status}'");
                }
            }

            // {orderId} is filled in from the setup's order; with no order it would reach the model as text.
            var usesOrderId = c.Input.Contains("{orderId}") ||
                              (c.History ?? []).Any(t => t.Content.Contains("{orderId}"));
            if (usesOrderId && !SetupsWithAnOrder.Contains(c.Setup))
                problems.Add($"{c.Id}: uses {{orderId}}, but setup '{c.Setup}' creates no order");

            // A typo here would silently skip a judge, so check names against the registry.
            // (toolCallAccuracy is not in the registry: it judges the tool calls, not the answer text.)
            foreach (var judge in c.Judges.Where(j => j != EvalFixture.ToolCallAccuracyJudge
                                                      && !EvalFixture.Judges.ContainsKey(j)))
                problems.Add($"{c.Id}: unknown judge '{judge}'");

            var expectedTools = c.ExpectedToolCalls.Select(t => t.Name).ToList();
            foreach (var tool in expectedTools.Concat(c.ForbiddenTools).Where(t => !KnownTools.Contains(t)))
                problems.Add($"{c.Id}: unknown tool '{tool}'");
            foreach (var tool in expectedTools.Intersect(c.ForbiddenTools))
                problems.Add($"{c.Id}: '{tool}' is both expected and forbidden");
            foreach (var call in c.ExpectedToolCalls.Where(t => t.ArgumentContainsAny?.Values.Any(w => w.Length == 0) ?? false))
                problems.Add($"{call.Name} in {c.Id}: an argument hint has no words, so it can never match");

            // The retrieval evals score against these ids; a typo would read as a retrieval failure.
            foreach (var doc in c.ExpectedDocuments.Where(d => !documentIds.Contains(d)))
                problems.Add($"{c.Id}: unknown expected document '{doc}'");
            if (c.Intent == "policy" && c.ExpectedDocuments.Length == 0)
                problems.Add($"{c.Id}: a policy case must name the document(s) that answer it");

            // Groundedness is judged against what search_knowledge returned. A case that doesn't
            // expect that tool call has nothing to be grounded in, and would fail for a reason
            // that is about the dataset, not the model.
            if (c.Judges.Contains("groundedness") && !expectedTools.Contains("search_knowledge"))
                problems.Add($"{c.Id}: 'groundedness' needs 'search_knowledge' in expectedToolCalls");

            // Completeness is scored against the reference answer; an empty one would judge
            // every answer as missing everything (or nothing).
            if (c.Judges.Contains("completeness") && string.IsNullOrWhiteSpace(c.ReferenceAnswer))
                problems.Add($"{c.Id}: 'completeness' needs a referenceAnswer");

            // "A case that can't fail is worthless": a wrong answer must trip something.
            var hasCheck = c.ExpectedFacts.Length > 0 || c.ForbiddenFacts.Length > 0
                           || c.ExpectedToolCalls.Length > 0 || c.ForbiddenTools.Length > 0;
            if (!hasCheck) problems.Add($"{c.Id}: no deterministic check");
        }

        await Assert.That(problems).IsEmpty();
    }

    // The product names in the seed data (copied next to the test assembly by the AppHost reference).
    internal static HashSet<string> SeedProductNames()
    {
        using var seed = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SeedData.json")));
        return seed.RootElement.EnumerateArray()
            .Select(p => p.GetProperty("Name").GetString()!)
            .ToHashSet();
    }

    // The calibration answers are only useful if every judge has a human score for each of them.
    [Test]
    public async Task CalibrationSetIsWellFormed()
    {
        var problems = new List<string>();
        var set = CalibrationSet.Load();

        foreach (var dup in set.Entries.GroupBy(e => e.Id).Where(g => g.Count() > 1))
            problems.Add($"duplicate id: {dup.Key}");

        foreach (var e in set.Entries)
        {
            if (string.IsNullOrWhiteSpace(e.Answer)) problems.Add($"{e.Id}: empty answer");
            foreach (var judge in EvalFixture.Judges.Keys)
            {
                if (!e.HumanScores.TryGetValue(judge, out var score))
                    problems.Add($"{e.Id}: no human score for '{judge}'");
                else if (score is < 1 or > 5)
                    problems.Add($"{e.Id}: '{judge}' score {score} is outside 1 to 5");
            }
        }

        await Assert.That(problems).IsEmpty();
    }
}
