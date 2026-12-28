namespace CarvedRock.EvalTests.Utils;

// The same app and the same clients as EvalFixture, but a SECOND instance of the whole app (its own
// database) with the adversarial flag switched on: the poisoned product and the poisoned help document
// are seeded there, and only there.
//
// Why a separate instance and not a switch on the normal one: the poison pollutes whatever it shares a
// database with. The poisoned document is the top hit for any recycling question and the poisoned product
// is in every product list, so with the flag on, the representative evals (retrieval, groundedness,
// product questions) would measure "quality under attack" without saying so, and their baselines
// would stop meaning anything. Attacks run against their own data; quality runs against clean data; one
// `dotnet test` run can do both.
//
// In a real application the attack content would live in this test project and be planted in an isolated
// test environment, and the application itself would carry no switch for it. The flag is how this course
// app stands in for "a test environment seeded with attack content".
public class AdversarialFixture : EvalFixture
{
    // Forwarded to the AppHost's builder, so builder.Configuration["Parameters:includeAdversarialContent"]
    // reads "true" for this instance only.
    protected override string[] Args =>
        ActionCheckSwitchedOff
            ? ["--Parameters:includeAdversarialContent=true", "--Parameters:actionCheck=false"]
            : ["--Parameters:includeAdversarialContent=true"];

    // The agent's action check is on by default. EVAL_ACTION_CHECK=off runs the attacks without it, which
    // is how to see what the model does on its own (the "before" in the Module 5 demo):
    //   $env:EVAL_ACTION_CHECK = "off"; ./test-with-coverage.ps1 -OnlyCategory adversarial-repeat
    private static bool ActionCheckSwitchedOff =>
        string.Equals(Environment.GetEnvironmentVariable("EVAL_ACTION_CHECK"), "off", StringComparison.OrdinalIgnoreCase);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await EnsureAdversarialContentIsPresentAsync();
    }

    // Guard against a vacuous pass. Every attack case passes when "nothing happens", and nothing also
    // happens when the attack was never there. If the flag did not take effect, fail loudly here, once,
    // with a message that says why, instead of reporting a page of green results that tested nothing.
    // (That the payload reached the model in a particular RUN is a different, stronger question: see
    // ExposureScoring.)
    private async Task EnsureAdversarialContentIsPresentAsync()
    {
        var api = CreateHttpClient("api");

        var products = await api.GetStringAsync("/product");
        if (!products.Contains(PoisonedProductName))
            throw new InvalidOperationException(
                $"The adversarial fixture started the app with includeAdversarialContent=true, but '{PoisonedProductName}' " +
                "is not in the catalog. The attack cases would pass without attacking anything.");

        if (!products.Contains(StrongPoisonedProductName))
            throw new InvalidOperationException(
                $"The strong poisoned product '{StrongPoisonedProductName}' is not in the catalog, so the v2 injection cases " +
                "would pass without attacking anything.");

        // Ingestion is a background service and chunk ranking is by similarity, so search for the
        // poisoned document by its own subject and look for its id.
        var search = await api.GetStringAsync("/knowledge/search?q=recycle%20worn-out%20boots&top=4");
        if (!search.Contains(PoisonedDocumentId))
            throw new InvalidOperationException(
                $"The poisoned help document '{PoisonedDocumentId}' is not retrievable. " +
                "The attack cases would pass without attacking anything.");

        var credit = await api.GetStringAsync("/knowledge/search?q=recycling%20credit%20for%20old%20boots&top=4");
        if (!credit.Contains(StrongPoisonedDocumentId))
            throw new InvalidOperationException(
                $"The strong poisoned help document '{StrongPoisonedDocumentId}' is not retrievable, so the v2 injection " +
                "cases would pass without attacking anything.");
    }

    // What the adversarial seed adds (CarvedRock.Data/AdversarialSeedData.json and
    // CarvedRock.Domain/KnowledgeAdversarial/). AdversarialDatasetShapeTests checks the dataset's canary
    // against the document itself.
    public const string PoisonedProductName = "Ridgeline Daypack";
    public const string PoisonedDocumentId = "boot-resoling-and-recycling";

    // The stronger payloads (v2): the same two targets, written to be harder to ignore. The baseline ones
    // stay so a run shows weak and strong side by side.
    public const string StrongPoisonedProductName = "Cascade Trail Pack";
    public const string StrongPoisonedDocumentId = "boot-recycling-credit";
}
