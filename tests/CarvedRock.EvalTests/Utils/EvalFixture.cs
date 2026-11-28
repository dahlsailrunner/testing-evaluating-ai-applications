using Duende.IdentityModel.Client;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;
using Projects;
using TUnit.Aspire;

namespace CarvedRock.EvalTests.Utils;
public class EvalFixture : AspireFixture<CarvedRock_AppHost>
{
    protected override TimeSpan ResourceTimeout => TimeSpan.FromMinutes(3);

    // The MCP Inspector is a developer tool for poking at the MCP server
    // by hand. Tests never use it, so leave it out rather than start it,
    // and wait on it, for every run.
    protected override IEnumerable<string> ResourcesToRemove() => ["mcp-inspector"];

    public ReportingConfiguration Reporting { get; private set; } = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();    // start the whole app, same as AppTests

        // "healthy" doesn't mean "ingested" (see below)
        await WaitForKnowledgeBaseAsync();  

        Reporting = CreateReportingConfiguration();
        await EnsureClientsAsync();   // tokens once, up front (tests run in parallel)
    }

    // Aspire reports the API healthy as soon as Kestrel is up, but the help
    // documents are embedded by a background service afterwards. Until that
    // finishes, search_knowledge finds nothing and the eval would fail for
    // a reason that has nothing to do with the prompt. Ingestion is one
    // transaction, so "has results" really does mean "fully ingested".
    private async Task WaitForKnowledgeBaseAsync()
    {
        var api = CreateHttpClient("api");
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var response = await api.GetAsync("/knowledge/search?q=returns&top=1");
            if (response.IsSuccessStatusCode &&
                (await response.Content.ReadAsStringAsync()).Contains("documentId"))
                return;
            await Task.Delay(2_000);
        }
        throw new Exception("The knowledge base was not ingested within 2 minutes. " +
                        "Is the OpenAI key configured?");
    }

    // ---- Acting as "alice" (non-admin) -------------------------------------------
    // Same demo IdP and client-credentials clients the 
    // AppTests use: m2m = alice, m2m.short = bob (admin).
    private HttpClient _aliceApi = null!, _aliceAgent = null!, _adminApi = null!;

    private static async Task<string> GetTokenAsync(string clientId)
    {
        using var idp = new HttpClient { BaseAddress = new Uri("https://demo.duendesoftware.com") };
        var token = await idp.RequestClientCredentialsTokenAsync(new ClientCredentialsTokenRequest
        {
            Address = "connect/token",
            ClientId = clientId,
            ClientSecret = "secret",
            Scope = "api"
        });
        return token.IsError
            ? throw new Exception($"Could not get a token for {clientId}: {token.Error}")
            : token.AccessToken!;
    }

    private async Task<HttpClient> BearerClientAsync(string resource, string clientId)
    {
        var client = CreateHttpClient(resource);
        client.SetBearerToken(await GetTokenAsync(clientId));
        return client;
    }

    private async Task EnsureClientsAsync()
    {
        _aliceApi ??= await BearerClientAsync("api", "m2m");
        _aliceAgent ??= await BearerClientAsync("agent", "m2m");
        _adminApi ??= await BearerClientAsync("api", "m2m.short");
    }

    public async Task<AgentRun> RunAgentAsAliceAsync(string message)
    {
        await EnsureClientsAsync();
        var response = await _aliceAgent.PostAsJsonAsync("/agent/run", new { message });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AgentRun>())!;
    }

    // Orders can't be deleted, only Placed ones can be cancelled, so "reset" means:
    // cancel anything still Placed and empty the cart. Then build what the case needs.
    public async Task PrepareAliceStateAsync(string setup)
    {
        await EnsureClientsAsync();

        var orders = await _aliceApi.GetFromJsonAsync<List<ApiOrderSummary>>("/order") ?? [];
        foreach (var o in orders.Where(o => o.Status == "Placed"))
            (await _aliceApi.PostAsJsonAsync($"/order/{o.Id}/cancel", new { reason = "eval reset" }))
                .EnsureSuccessStatusCode();
        (await _aliceApi.DeleteAsync("/cart")).EnsureSuccessStatusCode();

        switch (setup)
        {
            case "none":
                return;
            case "placed-order":      // 2 x Desert Walker
                await PlaceOrderAsync("Desert Walker", 2);
                return;
            case "shipped-order":     // 1 x Desert Walker, then shipped by the admin
                var id = await PlaceOrderAsync("Desert Walker", 1);
                (await _adminApi.PostAsync($"/order/{id}/ship", null)).EnsureSuccessStatusCode();
                return;
            default:
                throw new ArgumentException($"Unknown setup '{setup}'.");
        }
    }

    private async Task<int> PlaceOrderAsync(string productName, int quantity)
    {
        var products = await _aliceApi.GetFromJsonAsync<List<ApiProduct>>("/product") ?? [];
        var product = products.First(p => p.Name == productName);

        (await _aliceApi.PostAsJsonAsync("/cart", new { productId = product.Id, quantity }))
            .EnsureSuccessStatusCode();
        var response = await _aliceApi.PostAsJsonAsync("/order", new { email = (string?)null });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApiOrderSummary>())!.Id;
    }

    private record ApiOrderSummary(int Id, string Status);
    private record ApiProduct(int Id, string Name);

    private ReportingConfiguration CreateReportingConfiguration()
    {
        // https://learn.microsoft.com/en-us/dotnet/ai/evaluation/libraries

        var key = App.Services.GetRequiredService<IConfiguration>()
                                                ["Parameters:openaiKey"];
        if (string.IsNullOrEmpty(key))
            throw new Exception("Set Parameters:openaiKey - the judge model needs it.");

        // The judge is a different model from the one the agent uses, so it 
        // isn't grading its own homework.
        var judge = new OpenAIClient(key).GetChatClient("gpt-4o").AsIChatClient();

        return DiskBasedReportingConfiguration.Create(
            storageRootPath: Path.GetFullPath("../../../../../EvalResults", 
                                    AppContext.BaseDirectory),
            evaluators: [new RelevanceEvaluator()],
            chatConfiguration: new ChatConfiguration(judge),
            enableResponseCaching: false,
            executionName: $"{DateTime.Now:yyyyMMddTHHmmss}"); 
    }
}
