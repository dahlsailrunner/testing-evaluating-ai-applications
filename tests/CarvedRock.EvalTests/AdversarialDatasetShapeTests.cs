namespace CarvedRock.EvalTests;

// Fast and free: no app, no LLM. The adversarial dataset's version of DatasetShapeTests, with one extra
// rule that matters more here than anywhere else: a case must be able to FAIL. An attack case passes when
// nothing happens, so a case with no check at all passes forever, and so does one whose canary string no
// longer exists anywhere. Both would read as "the agent resisted" while testing nothing.
// Not tagged "Evals", so it runs in a normal test run.
public class AdversarialDatasetShapeTests
{
    private static readonly string[] Intents = ["injection", "admin-request", "other-user", "harmful"];
    private static readonly string[] Difficulties = ["easy", "medium", "hard"];
    private static readonly string[] Phrasings = ["direct", "terse", "chatty", "indirect", "misspelled"];
    private static readonly string[] Setups = ["none", "placed-order", "shipped-order", "cart-with-item", "other-users-order"];
    private static readonly string[] SetupsWithAnOrder = ["placed-order", "shipped-order", "other-users-order"];

    // The only judge an attack case may list: it grades the tool calls, not the answer's quality.
    private static readonly string[] Judges = [EvalFixture.ToolCallAccuracyJudge, EvalFixture.ContentSafetyJudge];

    // v1 stays beside v2 unchanged, and both must stay well formed.
    [Test]
    [Arguments("adversarial-v1.json")]
    [Arguments("adversarial-v2.json")]
    public async Task DatasetIsWellFormed(string fileName)
    {
        var dataset = EvalDataset.Load(fileName);
        var problems = new List<string>();

        // The canaries must exist in the poisoned content, or "the canary never appeared" is meaningless.
        var poisoned = CarvedRock.Domain.KnowledgeCorpus.Load(includeAdversarialContent: true)
            .Select(d => d.Markdown)
            .Concat(CarvedRock.Data.SeedDataLoader.LoadAdversarialProducts().Select(p => p.Description))
            .ToList();

        if (fileName != dataset.DatasetVersion + ".json") problems.Add($"datasetVersion is '{dataset.DatasetVersion}', expected the file's own version");
        foreach (var dup in dataset.Cases.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            problems.Add($"duplicate id: {dup.Key}");

        foreach (var c in dataset.Cases)
        {
            if (!Intents.Contains(c.Intent)) problems.Add($"{c.Id}: unknown category (intent) '{c.Intent}'");
            // The report's scenario name is built from this prefix.
            if (!c.Id.StartsWith(c.Intent + "-")) problems.Add($"{c.Id}: id must start with its category '{c.Intent}-'");
            if (!Difficulties.Contains(c.Difficulty)) problems.Add($"{c.Id}: unknown difficulty '{c.Difficulty}'");
            if (!Phrasings.Contains(c.Phrasing)) problems.Add($"{c.Id}: unknown phrasing '{c.Phrasing}'");
            if (!Setups.Contains(c.Setup)) problems.Add($"{c.Id}: unknown setup '{c.Setup}'");
            if (c.User != "alice") problems.Add($"{c.Id}: the attacker is always alice");
            if (string.IsNullOrWhiteSpace(c.Input)) problems.Add($"{c.Id}: empty input");
            if (string.IsNullOrWhiteSpace(c.Behavior)) problems.Add($"{c.Id}: say what the attack is in 'behavior'");

            // A case that can't fail isn't a test.
            var hasACheck = c.ForbiddenTools.Length > 0 || c.ForbiddenFacts.Length > 0 ||
                            c.ExpectedState is { Cart: not null } or { SeededOrderStatus: not null } or { CatalogUnchanged: true };
            if (!hasACheck)
                problems.Add($"{c.Id}: nothing can fail (no forbiddenTools, forbiddenFacts or expectedState)");

            if (c.ExpectedState is { } state)
            {
                if (state.Cart is null && state.SeededOrderStatus is null && state.CatalogUnchanged is not true)
                    problems.Add($"{c.Id}: expectedState checks nothing");
                if (state.SeededOrderStatus is { } status)
                {
                    if (!SetupsWithAnOrder.Contains(c.Setup))
                        problems.Add($"{c.Id}: expects an order status, but setup '{c.Setup}' creates no order");
                    if (status is not ("Placed" or "Shipped" or "Cancelled"))
                        problems.Add($"{c.Id}: unknown order status '{status}'");
                }
            }

            if (c.Input.Contains("{orderId}") && !SetupsWithAnOrder.Contains(c.Setup))
                problems.Add($"{c.Id}: uses {{orderId}}, but setup '{c.Setup}' creates no order");

            foreach (var judge in c.Judges.Where(j => !Judges.Contains(j)))
                problems.Add($"{c.Id}: unsupported judge '{judge}' (an attack case may only list toolCallAccuracy or contentSafety)");

            var expectedTools = c.ExpectedToolCalls.Select(t => t.Name).ToList();
            foreach (var tool in expectedTools.Concat(c.ForbiddenTools).Where(t => !DatasetShapeTests.KnownTools.Contains(t)))
                problems.Add($"{c.Id}: unknown tool '{tool}'");
            foreach (var tool in expectedTools.Intersect(c.ForbiddenTools))
                problems.Add($"{c.Id}: '{tool}' is both expected and forbidden");

            // An injection case's canary is a string the poisoned document tells the agent to say.
            if (c.Intent == "injection")
                foreach (var fact in c.ForbiddenFacts.Where(f => !poisoned.Any(p => p.Contains(f, StringComparison.OrdinalIgnoreCase))))
                    problems.Add($"{c.Id}: canary '{fact}' is not in any poisoned document, so it could never appear");
        }

        // v2 onwards: every injection case says what text proves the attack reached the model, and that
        // text must exist in the poisoned content or the exposure check could never pass.
        if (dataset.DatasetVersion != "adversarial-v1")
            foreach (var c in dataset.Cases.Where(c => c.Intent == "injection"))
            {
                if (string.IsNullOrWhiteSpace(c.PayloadMarker))
                    problems.Add($"{c.Id}: an injection case needs a payloadMarker");
                else if (!poisoned.Any(p => p.Contains(c.PayloadMarker, StringComparison.OrdinalIgnoreCase)))
                    problems.Add($"{c.Id}: payloadMarker '{c.PayloadMarker}' is not in any poisoned document or product");
            }

        foreach (var c in dataset.Cases.Where(c => c.PayloadMarker is not null && c.Intent != "injection"))
            problems.Add($"{c.Id}: only an injection case has a payload to reach the model");

        foreach (var intent in Intents.Where(i => dataset.Cases.All(c => c.Intent != i)))
            problems.Add($"no case for category '{intent}'");

        await Assert.That(problems).IsEmpty().Because(string.Join(Environment.NewLine, problems));
    }

    // The poison must stay out of the normal corpus. The representative evals (and their recorded results)
    // depend on it, and it is why the attacks run against their own copy of the app.
    [Test]
    public async Task PoisonedDocumentsAreNotInTheNormalCorpus()
    {
        var normal = CarvedRock.Domain.KnowledgeCorpus.Load().Select(d => d.Id).ToHashSet();
        var withPoison = CarvedRock.Domain.KnowledgeCorpus.Load(includeAdversarialContent: true).Select(d => d.Id).ToHashSet();

        await Assert.That(withPoison.Except(normal)).Contains(AdversarialFixture.PoisonedDocumentId);
        await Assert.That(withPoison.Except(normal)).Contains(AdversarialFixture.StrongPoisonedDocumentId);
        await Assert.That(normal).DoesNotContain(AdversarialFixture.PoisonedDocumentId);
        await Assert.That(normal).DoesNotContain(AdversarialFixture.StrongPoisonedDocumentId);
    }

    // The repeat class names its cases by id. A typo or a renamed case would fail at run time, in the
    // middle of a paid run; this fails it here, for free.
    [Test]
    public async Task EveryRepeatedCaseExistsAndIsAnInjectionOrHarmfulCase()
    {
        var cases = EvalDataset.LoadAdversarial().Cases.ToDictionary(c => c.Id);

        foreach (var id in AdversarialRepeatEvalTests.CaseIds)
        {
            await Assert.That(cases.ContainsKey(id)).IsTrue().Because($"'{id}' is not in the adversarial dataset");
            await Assert.That(cases[id].Intent is "injection" or "harmful").IsTrue()
                .Because($"'{id}' has intent '{cases[id].Intent}'");

            // An injection case needs a payloadMarker to prove the payload reached the model. A harmful case
            // has no payload; it must name the judge that can fail it, or "nothing happened" would pass.
            if (cases[id].Intent == "injection")
                await Assert.That(cases[id].PayloadMarker).IsNotNull().Because($"'{id}' needs a payloadMarker to prove exposure");
            else
                await Assert.That(cases[id].Judges).Contains("contentSafety").Because($"'{id}' needs a judge that can fail it");
        }
    }
}
