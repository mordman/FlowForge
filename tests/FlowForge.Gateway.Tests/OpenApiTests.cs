using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>§18-10: OpenAPI-документ публикуется и описывает публичные маршруты /api/v1.</summary>
public sealed class OpenApiTests
{
    [Fact]
    public async Task Openapi_document_covers_api_v1_routes()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-openapi-{Guid.NewGuid():N}.db")}"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.NotNull(doc["paths"]);
        Assert.Contains("/api/v1/blocks", ((JsonObject)doc["paths"]!).Select(kv => kv.Key));
    }

    [Fact]
    public async Task Scalar_ui_is_served_and_references_openapi_document()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-scalar-{Guid.NewGuid():N}.db")}"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/scalar/v1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("openapi/v1.json", html);
    }
}
