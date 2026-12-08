using CarvedRock.Core;

namespace CarvedRock.EvalTests;

// Fast and free, like DatasetShapeTests: a case the endpoint would reject with a 400 would fail an eval
// for a reason that has nothing to do with the prompt. These limits mirror DescribeProductRequest.Validate
// (the Agent project is not referenced from here), so a change there should show up here too.
public class DescribeDatasetShapeTests
{
    [Test]
    public async Task DescribeDatasetIsWellFormed()
    {
        var dataset = DescribeDataset.Load();
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(dataset.DatasetVersion)) problems.Add("missing datasetVersion");
        foreach (var dup in dataset.Cases.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            problems.Add($"duplicate id: {dup.Key}");

        foreach (var c in dataset.Cases)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) problems.Add($"{c.Id}: empty name");
            else if (c.Name.Length > ProductLimits.MaxNameLength)
                problems.Add($"{c.Id}: name is {c.Name.Length} characters, the limit is {ProductLimits.MaxNameLength}");
            if (!Constants.Categories.Contains(c.Category)) problems.Add($"{c.Id}: unknown category '{c.Category}'");
            if (c.KeyFeatures.Length is 0 or > 8) problems.Add($"{c.Id}: needs 1 to 8 key features");
            foreach (var f in c.KeyFeatures.Where(f => string.IsNullOrWhiteSpace(f) || f.Length > 100))
                problems.Add($"{c.Id}: key feature is blank or over 100 characters: '{f}'");
            if (string.IsNullOrWhiteSpace(c.Why)) problems.Add($"{c.Id}: say why this case is here");
        }

        await Assert.That(problems).IsEmpty();
    }
}
