namespace CarvedRock.EvalTests;

// Test output is long and these messages (repeat results, advisory warnings) are easy to lose in it.
// A line of dashes above and below makes them stand out when scanning a report.
public static class OutputBanner
{
    private static readonly string Rule = new('-', 80);

    public static string Wrap(string content) => $"{Rule}{Environment.NewLine}{content}{Environment.NewLine}{Rule}";
}
