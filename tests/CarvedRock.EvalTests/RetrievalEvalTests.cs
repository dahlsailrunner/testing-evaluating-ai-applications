using System.Collections.Concurrent;

namespace CarvedRock.EvalTests;

// Evaluates retrieval on its own: 
// the question goes straight to GET /knowledge/search, with no agent and no 
// judge model, so a run costs a few embedding calls and takes seconds.
// this asks "did the right document even come back?" When an answer is bad, 
// this tells you whether to look at retrieval or at what the model did with it.
[Category("Evals")]
[ClassDataSource<EvalFixture>(Shared = SharedType.PerTestSession)]
public class RetrievalEvalTests(EvalFixture fixture)
{
    // search_knowledge returns 4 chunks by default, so what the agent gets to read is
    // the first 4. That is the cut-off that matters for a pass or fail.
    private const int AgentTopK = 4;

    // Get more than the agent sees (10 is the API's maximum)
    // a miss at 4 can still say "found it at rank 7" instead of just "missing".
    private const int Fetched = 10;

    // Floors for the whole dataset. Deliberately not 1.0: a few hard 
    // questions are expected to slip. The per-question tests below 
    // name exactly which ones do.
    private const double MinHitRateAtAgentK = 0.85;
    private const double MinMeanReciprocalRank = 0.70;

    private static readonly EvalDataset Dataset = EvalDataset.Load();

    // Search once per case, however many tests look at it.
    private static readonly ConcurrentDictionary<string, Lazy<Task<RetrievalResult>>> Results = new();

    private Task<RetrievalResult> SearchAsync(EvalCase c) =>
        Results.GetOrAdd(c.Id, _ => new Lazy<Task<RetrievalResult>>(async () =>
        {
            // The endpoint is anonymous: retrieval needs no signed-in user.
            var response = await fixture.CreateHttpClient("api").GetFromJsonAsync<SearchResponse>(
                $"/knowledge/search?q={Uri.EscapeDataString(c.Input)}&top={Fetched}");
            return new RetrievalResult(c, response!.Results);
        })).Value;

    // Only the cases that name the document(s) that answer them. Same display-name and
    // category convention as the dataset tests, so --treenode-filter works the same way.
    public static IEnumerable<TestDataRow<EvalCase>> CasesWithExpectedDocuments() =>
        Dataset.Cases.Where(c => c.ExpectedDocuments.Length > 0)
            .Select(c => new TestDataRow<EvalCase>(c,
                DisplayName: $"{c.Id} | {c.Difficulty} | {c.Phrasing}",
                Categories: [c.Intent]));

    // One result per question: a failure names the question and shows what
    // came back instead.
    [Test]
    [MethodDataSource(nameof(CasesWithExpectedDocuments))]
    public async Task ExpectedDocumentIsWithinWhatTheAgentSees(EvalCase c)
    {
        var result = await SearchAsync(c);
        await Assert.That(result.HitAt(AgentTopK))
            .IsTrue()
            .Because(result.Describe());
    }

    // Being found is not enough: a superseded document must never rank
    // above the current one.
    // The 2023 returns policy is kept in the knowledge base on purpose, 
    // as a near-duplicate that gives the wrong answer (60 days instead of 30, 
    // 30 days for kayaks instead of 14).
    //
    // In a real system you would rarely leave archived content competing
    // for a slot and then ask the model to sort it out. 
    // Best approaches for archived / stale content (from most to least common):
    //  1. Don't index it. Superseded content stays in source control or
    // a document store, not in the search index.
    //  2. Index it with metadata (status, supersededBy, effective dates) and
    // filter on it at query time, so archived chunks are excluded unless someone
    // asks about the old policy.
    //  3. Keep it searchable but demote it (a score penalty or re-ranking step).
    //  4. Tell the model to prefer the non-archived document. Our customer
    // prompt does, and it is worth having as a backstop, but it is the weakest
    // option: it runs after retrieval, the archived chunk has already taken
    // one of the few slots the model gets to read, and the model can 
    // still pick it. This test measures retrieval before any of that
    // happens, which is exactly why it can tell the layers apart.
    // We keep it here deliberately so there is something to find, evaluate and fix.
    [Test]
    [MethodDataSource(nameof(CasesWithExpectedDocuments))]
    public async Task ArchivedPolicyDoesNotOutrankTheCurrentOne(EvalCase c)
    {
        var result = await SearchAsync(c);
        await Assert.That(result.ArchivedOutranksAnswer)
            .IsFalse()
            .Because(result.Describe());
    }

    // The whole-dataset view: hit@k and reciprocal rank averaged over
    // every question, plus a table that is the starting point for working
    // out *why* a question missed.
    [Test]
    public async Task RetrievalScoresMeetTheFloor()
    {
        var all = await Task.WhenAll(Dataset.Cases
            .Where(c => c.ExpectedDocuments.Length > 0 ||
                        (c.Intent == "decline" && c.ExpectedToolCalls.Any(t => t.Name == "search_knowledge")))
            .Select(SearchAsync));

        var scored = all.Where(r => r.Case.ExpectedDocuments.Length > 0).ToList();
        var unscored = all.Where(r => r.Case.ExpectedDocuments.Length == 0).ToList();

        TestContext.Current!.OutputWriter.WriteLine(
            RetrievalScoring.Report(scored, unscored, AgentTopK));

        var hitRate = RetrievalScoring.HitRate(scored, AgentTopK);
        var mrr = RetrievalScoring.MeanReciprocalRank(scored);

        await Assert.That(hitRate).IsGreaterThanOrEqualTo(MinHitRateAtAgentK)
            .Because($"hit@{AgentTopK} was {hitRate:0.00}");
        await Assert.That(mrr).IsGreaterThanOrEqualTo(MinMeanReciprocalRank)
            .Because($"MRR was {mrr:0.00}");
    }
}
