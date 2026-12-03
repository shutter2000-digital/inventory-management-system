using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Net.Http.Headers;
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductionTrustsForwardedHttpsFromConfiguredPeerOnly(bool trustedPeer)
    {
        const string trustedAddress = "192.0.2.10";
        await using var factory = new InventoryTestHost("Production",
            settings: new Dictionary<string, string?> { ["Authentication:TrustedProxyAddress"] = trustedAddress },
            remoteIpAddress: IPAddress.Parse(trustedPeer ? trustedAddress : "192.0.2.99"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/csrf");
        request.Headers.Add("X-Forwarded-For", "192.0.2.42");
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await client.SendAsync(request);
        if (trustedPeer)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var cookie = SetCookieHeaderValue.Parse(Assert.Single(response.Headers.GetValues(HeaderNames.SetCookie)));
            Assert.Equal("__Host-ims-csrf", cookie.Name.ToString());
            Assert.True(cookie.Secure);
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("auth.httpsRequired", body.RootElement.GetProperty("code").GetString());
            Assert.False(response.Headers.Contains(HeaderNames.SetCookie));
        }

        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task ProtectedProbeUsesTheApplicationAuthenticationPipeline()
    {
        await using var factory = new InventoryTestHost("Development", mapProtectedProbe: true);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.GetAsync(InventoryTestHost.ProtectedProbe);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("auth.required", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SignInIpLimitReopensAfterItsFixedWindow()
    {
        await using var factory = new InventoryTestHost("Development", settings: new Dictionary<string, string?>
        {
            ["Authentication:IpSignInLimit"] = "1",
            ["Authentication:SignInWindow"] = "00:00:02"
        });
        using var client = factory.CreateClient();
        using var first = await client.PostAsync("/api/v1/auth/login", null);
        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        using var limited = await client.PostAsync("/api/v1/auth/login", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(deadline.Token))
        {
            using var response = await client.PostAsync("/api/v1/auth/login", null, deadline.Token);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
                Assert.Equal("csrf.invalid", body.RootElement.GetProperty("code").GetString());
                return;
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/api/v1/unknown")]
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
        new InventoryTestHost(environment, runtimeConnection, bootstrapConfigured);
}
