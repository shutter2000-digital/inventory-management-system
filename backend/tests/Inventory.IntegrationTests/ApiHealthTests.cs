using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class ApiHealthTests
{
    [Fact]
    public async Task LivenessDoesNotRequireDatabaseConfiguration()
    {
        await using var factory = CreateFactory("Development");
        using var client = factory.CreateClient();

        await AssertHealthAsync(client, "/health/live", HttpStatusCode.OK, "Healthy");
        await AssertHealthAsync(client, "/health/ready", HttpStatusCode.ServiceUnavailable, "Unhealthy");
    }

    [Fact]
    public async Task DevelopmentOpenApiDescribesLiveness()
    {
        await using var factory = CreateFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = body.RootElement.GetProperty("paths");
        Assert.Equal("GetLiveness", paths.GetProperty("/health/live").GetProperty("get")
            .GetProperty("operationId").GetString());
        Assert.False(paths.TryGetProperty("/health/ready", out _));
    }

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/api/v1/unknown")]
    [InlineData("/api/v1/auth/login")]
    public async Task MissingProductionRoutesReturnProblemDetails(string path)
    {
        await using var factory = CreateFactory("Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("resource.notFound", body.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
    }

    internal static async Task AssertHealthAsync(
        HttpClient client, string route, HttpStatusCode expectedCode, string expectedStatus)
    {
        using var response = await client.GetAsync(route);

        Assert.Equal(expectedCode, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedStatus, body.RootElement.GetProperty("status").GetString());
        Assert.Single(body.RootElement.EnumerateObject());
    }

    internal static WebApplicationFactory<Program> CreateFactory(
        string environment, string? runtimeConnection = null, bool bootstrapConfigured = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:InventoryRuntime"] = runtimeConnection,
                    ["ConnectionStrings:InventoryMigrations"] = null,
                    ["DATABASE_URL"] = null,
                    ["DATABASE_MIGRATION_URL"] = null,
                    ["Identity:Bootstrap:Username"] = bootstrapConfigured ? "synthetic-auto-bootstrap" : null,
                    ["Identity:Bootstrap:DisplayName"] = bootstrapConfigured ? "Synthetic Staff" : null,
                    ["Identity:Bootstrap:Password"] = bootstrapConfigured ? $"Temporary!1{Guid.NewGuid():N}" : null
                }));
        });
}
