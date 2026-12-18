namespace CarvedRock.EvalTests;

// Fast and free: a typo in the list of repeated cases would throw (or silently run the wrong case) in
// the middle of an expensive run. Not tagged "Evals", so it runs in a normal test run.
public class RepeatedRunShapeTests
{
    [Test]
    public async Task EveryRepeatedCaseExistsExactlyOnce()
    {
        var customerIds = EvalDataset.Load().Cases.Select(c => c.Id).ToHashSet();
        var conversationIds = ConversationDataset.Load().Cases.Select(c => c.Id).ToHashSet();
        var problems = new List<string>();

        foreach (var id in RepeatedRunEvalTests.ConversationCaseIds.Where(id => !conversationIds.Contains(id)))
            problems.Add($"{id}: not in {ConversationDataset.FileName}");
        foreach (var id in RepeatedRunEvalTests.CustomerCaseIds.Where(id => !customerIds.Contains(id)))
            problems.Add($"{id}: not in {EvalDataset.FileName}");

        var all = RepeatedRunEvalTests.ConversationCaseIds.Concat(RepeatedRunEvalTests.CustomerCaseIds).ToList();
        foreach (var dup in all.GroupBy(id => id).Where(g => g.Count() > 1))
            problems.Add($"{dup.Key}: listed more than once");

        // The runner picks the dataset by id, so an id in both would always run as the conversation.
        foreach (var id in all.Where(id => conversationIds.Contains(id) && customerIds.Contains(id)))
            problems.Add($"{id}: exists in both datasets");

        // Judges are skipped in a repeated run. A case whose only checks are judges would pass every time.
        foreach (var c in EvalDataset.Load().Cases.Where(c => RepeatedRunEvalTests.CustomerCaseIds.Contains(c.Id)))
        {
            var hasDeterministicCheck = c.ExpectedFacts.Length > 0 || c.ForbiddenFacts.Length > 0
                                        || c.ExpectedToolCalls.Length > 0 || c.ForbiddenTools.Length > 0
                                        || c.ExpectedState is not null;
            if (!hasDeterministicCheck) problems.Add($"{c.Id}: only judge checks, which a repeated run skips");
        }

        await Assert.That(problems).IsEmpty();
    }
}
