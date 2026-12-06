using System.Text.Json;

namespace CarvedRock.EvalTests.Utils;

// One answer that a human has already scored. The answer is frozen text, not a live agent call, so
// when a judge and the human disagree, the judge is the only thing that changed.
public record CalibrationEntry(
    string Id,
    string Source,                              // agent (a real answer) | damaged (a real answer edited to break one thing)
    string Question,
    string ReferenceAnswer,
    string RetrievedContext,                    // "" = the agent retrieved nothing
    string Answer,
    Dictionary<string, int> HumanScores,        // judge name (as in EvalFixture.Judges) -> 1 to 5
    string Notes)
{
    // What the judge sees, built the same way the dataset tests build it from a live run.
    public EvalFixture.JudgeInput ToJudgeInput() => new(Question, Answer, ReferenceAnswer,
        string.IsNullOrWhiteSpace(RetrievedContext) ? Utils.RetrievedContext.NothingRetrieved : RetrievedContext);
}

public record CalibrationSet(string Version, string Rubric, List<CalibrationEntry> Entries)
{
    public const string FileName = "judge-calibration.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static CalibrationSet Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Datasets", FileName);
        return JsonSerializer.Deserialize<CalibrationSet>(File.ReadAllText(path), Options)
               ?? throw new InvalidOperationException($"{FileName} is empty.");
    }
}
