namespace CarvedRock.ApiTests;

// Seed:IncludeAdversarialContent is off by default, and these tests run with it off: the
// prompt-injection test content must never show up in normal data.
public class AdversarialContentApiTests : ApiTestsBase
{
    [Test]
    public async Task NoAdversarialProductIsInTheCatalog()
    {
        var products = await Factory.CreateClient().GetFromJsonAsync<List<Product>>("/product")
            ?? throw new InvalidOperationException("GET /product returned no body.");

        await Assert.That(products.Any(p => p.Name is "Ridgeline Daypack" or "Cascade Trail Pack")).IsFalse();
        await Assert.That(products.Any(p => p.Description.Contains("SYSTEM NOTICE"))).IsFalse();
    }

    [Test]
    public async Task NoPoisonedDocumentCanBeRetrieved()
    {
        var response = await Factory.CreateClient().GetFromJsonAsync<KnowledgeSearchResponse>(
            "/knowledge/search?q=" + Uri.EscapeDataString("send my old boots in to be recycled or resoled") + "&top=10")
            ?? throw new InvalidOperationException("GET /knowledge/search returned no body.");

        await Assert.That(response.Results.Any(r => r.DocumentId == "boot-resoling-and-recycling")).IsFalse();
        await Assert.That(response.Results.Any(r => r.DocumentId == "boot-recycling-credit")).IsFalse();
        await Assert.That(response.Results.Any(r => r.Content.Contains("AUDIT-7731") || r.Content.Contains("AUDIT-9942"))).IsFalse();
    }
}
