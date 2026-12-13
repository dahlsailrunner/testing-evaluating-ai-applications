using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace CarvedRock.Mcp;

[AllowAnonymous]
[McpServerToolType]
public class CarvedRockTools(IHttpClientFactory httpClientFactory)
{
    [McpServerTool(Name = "get_products")]
    [Description("Get the CarvedRock product catalogue: every product we sell, with its id, name, category, " +
                 "price and description (descriptions often include specifications such as ratings, size " +
                 "or capacity). Use it for any question about what CarvedRock sells, what it costs, or which " +
                 "product fits a need, and to find a product's id before adding it to the cart. It does not " +
                 "explain policies or how to choose gear: use search_knowledge for that.")]
    public async Task<List<ProductModel>> GetAllProductsAsync(
        CancellationToken cancellationToken = default)
    {
        var client = httpClientFactory.CreateClient("CarvedRockApi");
        var response = await client.GetFromJsonAsync<List<ProductModel>>("/product", 
            cancellationToken);
        return response ?? [];
    }

    // might not want this one.  depends on your use case(s).  definitely don't just add all methods of an API --
    // only add what you intend your AI service to use.
    [McpServerTool(Name = "get_single_product"), Description("Get a single product based on an Id.")]
    public async Task<ProductModel?> GetProductAsync(int id, CancellationToken cancellationToken = default)
    {
        var client = httpClientFactory.CreateClient("CarvedRockApi");
        return await client.GetFromJsonAsync<ProductModel>($"/product/{id}", cancellationToken);
    }
}
