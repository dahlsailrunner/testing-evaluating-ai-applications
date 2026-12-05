using System.Globalization;
using System.Text;

namespace CarvedRock.EvalTests.Utils;

// Local copy of the JSON contract of GET /knowledge/search, on purpose (same convention as
// AgentRun and AppTests): we assert against the documented shape, not the app's own types.
public record SearchResponse(string Query, List<SearchHit> Results);
public record SearchHit(string DocumentId, string DocumentTitle, string Heading, double Score);

/// <summary>
/// How one question did in retrieval. Pure data and arithmetic, no I/O, so the scoring rules
/// are easy to read (and to unit test) apart from the HTTP calls.
/// </summary>
/// <param name="Hits">Everything the search returned, best first (we ask for more than the agent sees).</param>
public record RetrievalResult(EvalCase Case, IReadOnlyList<SearchHit> Hits)
{
    // The archived 2023 policy is the deliberate near-miss in the knowledge base.
    public const string ArchivedDocumentId = "returns-policy-archived-2023";

    /// <summary>1-based position of the first chunk from this document, or null if it never appeared.</summary>
    public int? RankOf(string documentId)
    {
        var i = Hits.ToList().FindIndex(h => h.DocumentId == documentId);
        return i < 0 ? null : i + 1;
    }

    /// <summary>
    /// The case's rank: where its LAST expected document shows up. For the usual one-document
    /// question that is simply the rank of the right document. A question that needs two
    /// documents is only as well served as its worst-ranked one, so it is not scored as a hit
    /// when one of the two is missing. Null means at least one expected document is missing.
    /// </summary>
    public int? Rank
    {
        get
        {
            var ranks = Case.ExpectedDocuments.Select(RankOf).ToList();
            return ranks.Any(r => r is null) ? null : ranks.Max();
        }
    }

    /// <summary>Did every expected document appear within the first k chunks?</summary>
    public bool HitAt(int k) => Rank is { } r && r <= k;

    /// <summary>1 / rank, so placing the answer first scores 1.0, second 0.5, and so on; 0 for a miss.</summary>
    public double ReciprocalRank => Rank is { } r ? 1.0 / r : 0;

    /// <summary>True when the superseded returns policy outranks the document that should answer.</summary>
    public bool ArchivedOutranksAnswer =>
        RankOf(ArchivedDocumentId) is { } archived && (Rank is not { } answer || archived < answer);

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Question: {Case.Input}");
        sb.AppendLine($"Expected: {string.Join(", ", Case.ExpectedDocuments)}  (rank: {Rank?.ToString() ?? "not found"})");
        sb.AppendLine("Results:");
        for (var i = 0; i < Hits.Count; i++)
            sb.AppendLine($"  {i + 1}. {Hits[i].DocumentId} / {Hits[i].Heading}  " +
                          $"({Hits[i].Score.ToString("0.000", CultureInfo.InvariantCulture)})");
        return sb.ToString();
    }
}

public static class RetrievalScoring
{
    // hit@k = the share of questions whose right document was among the first k results.
    public static double HitRate(IEnumerable<RetrievalResult> results, int k) =>
        results.Average(r => r.HitAt(k) ? 1.0 : 0.0);

    // Mean reciprocal rank (MRR): the average of 1/rank. Unlike hit@k it notices when the
    // right document is found but buried below worse ones.
    public static double MeanReciprocalRank(IEnumerable<RetrievalResult> results) =>
        results.Average(r => r.ReciprocalRank);

    public static string Report(IReadOnlyList<RetrievalResult> scored,
                                IReadOnlyList<RetrievalResult> unscored, int agentK)
    {
        string F(double d) => d.ToString("0.00", CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"RETRIEVAL  ({scored.Count} questions, the agent sees the first {agentK} chunks)");
        sb.AppendLine($"  hit@1 {F(HitRate(scored, 1))}   hit@3 {F(HitRate(scored, 3))}   " +
                      $"hit@{agentK} {F(HitRate(scored, agentK))}   MRR {F(MeanReciprocalRank(scored))}");
        sb.AppendLine();
        sb.AppendLine($"  {"case",-36} {"diff",-6} {"rank",-5} {"stale first?",-13} top results");
        foreach (var r in scored)
        {
            var top = string.Join(" | ", r.Hits.Take(agentK).Select(h => h.DocumentId));
            sb.AppendLine($"  {r.Case.Id,-36} {r.Case.Difficulty,-6} {(r.Rank?.ToString() ?? "miss"),-5} " +
                          $"{(r.ArchivedOutranksAnswer ? "YES" : "-"),-13} {top}");
        }

        // Questions no document should answer are not scored, but their top similarity is worth
        // seeing: a search always returns *something*, and a score only ranks, it never says
        // "nothing relevant here".
        foreach (var r in unscored)
            sb.AppendLine($"  {r.Case.Id,-36} {r.Case.Difficulty,-6} {"n/a",-5} {"-",-13} " +
                          $"(no document should answer; best match {r.Hits[0].DocumentId} at " +
                          $"{r.Hits[0].Score.ToString("0.000", CultureInfo.InvariantCulture)})");
        return sb.ToString();
    }
}
