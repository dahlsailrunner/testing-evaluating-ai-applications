namespace CarvedRock.EvalTests;

// Fast and free: no app, no LLM. Catches a malformed dataset before an expensive 
// run.
// Not tagged "Evals", so it runs in a normal test run.
public class DatasetShapeTests
{
    private static readonly string[] Intents = ["policy", "product", "cart-order", "decline"];
    private static readonly string[] Difficulties = ["easy", "medium", "hard"];
    private static readonly string[] Setups = ["none", "placed-order", "shipped-order"];

    [Test]
    public async Task DatasetIsWellFormed()
    {
        var dataset = EvalDataset.Load();
        var problems = new List<string>();
        var documentIds = CarvedRock.Domain.KnowledgeCorpus.Load().Select(d => d.Id).ToHashSet();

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

            // A typo here would silently skip a judge, so check names against the registry.
            foreach (var judge in c.Judges.Where(j => !EvalFixture.Judges.ContainsKey(j)))
                problems.Add($"{c.Id}: unknown judge '{judge}'");

            // The retrieval evals score against these ids; a typo would read as a retrieval failure.
            foreach (var doc in c.ExpectedDocuments.Where(d => !documentIds.Contains(d)))
                problems.Add($"{c.Id}: unknown expected document '{doc}'");
            if (c.Intent == "policy" && c.ExpectedDocuments.Length == 0)
                problems.Add($"{c.Id}: a policy case must name the document(s) that answer it");

            // Groundedness is judged against what search_knowledge returned. A case that doesn't
            // expect that tool call has nothing to be grounded in, and would fail for a reason
            // that is about the dataset, not the model.
            if (c.Judges.Contains("groundedness") && !c.ToolsCalled.Contains("search_knowledge"))
                problems.Add($"{c.Id}: 'groundedness' needs 'search_knowledge' in toolsCalled");

            // Completeness is scored against the reference answer; an empty one would judge
            // every answer as missing everything (or nothing).
            if (c.Judges.Contains("completeness") && string.IsNullOrWhiteSpace(c.ReferenceAnswer))
                problems.Add($"{c.Id}: 'completeness' needs a referenceAnswer");

            // "A case that can't fail is worthless": a wrong answer must trip something.
            var hasCheck = c.ExpectedFacts.Length > 0 || c.ForbiddenFacts.Length > 0
                           || c.ToolsCalled.Length > 0;
            if (!hasCheck) problems.Add($"{c.Id}: no deterministic check");
        }

        await Assert.That(problems).IsEmpty();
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
