using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Inventory.Api.Auth;
using Inventory.Application.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Inventory.IntegrationTests;

internal sealed class InventoryTestHost(
    string environment,
    string? runtimeConnection = null,
    bool bootstrapConfigured = false,
    TimeProvider? timeProvider = null,
    IReadOnlyDictionary<string, string?>? settings = null,
    IPAddress? remoteIpAddress = null,
    bool mapProtectedProbe = false,
    Action<IEndpointRouteBuilder>? mapTestEndpoints = null,
    Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    internal const string ProtectedProbe = "/api/v1/test-protected-probe";
    private readonly string directory = Directory.CreateTempSubdirectory("ims-api-test-").FullName;
    internal string KeyDirectory => Path.Combine(directory, "keys");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        var keyPath = Directory.CreateDirectory(KeyDirectory);
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:InventoryRuntime"] = runtimeConnection,
            ["ConnectionStrings:InventoryMigrations"] = null,
            ["DATABASE_URL"] = null,
            ["DATABASE_MIGRATION_URL"] = null,
            ["Identity:Bootstrap:Username"] = bootstrapConfigured ? "synthetic-auto-bootstrap" : null,
            ["Identity:Bootstrap:DisplayName"] = bootstrapConfigured ? "Synthetic Staff" : null,
            ["Identity:Bootstrap:Password"] = bootstrapConfigured ? $"Temporary!1{Guid.NewGuid():N}" : null,
            ["Authentication:DataProtectionKeyPath"] = keyPath.FullName,
            ["Authentication:DataProtectionCertificatePath"] = null,
            ["Authentication:DataProtectionCertificatePassword"] = null
        };

        if (environment == "Production")
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=IMS Test Keys", rsa, HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment, critical: true));
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var password = Guid.NewGuid().ToString("N");
            var certificatePath = Path.Combine(directory, "test-keys.pfx");
            File.WriteAllBytes(certificatePath, certificate.Export(X509ContentType.Pfx, password));
            values["Authentication:DataProtectionCertificatePath"] = certificatePath;
            values["Authentication:DataProtectionCertificatePassword"] = password;
        }

        if (settings is not null)
        {
            foreach (var (key, value) in settings)
            {
                values[key] = value;
            }
        }

        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(values));
        builder.ConfigureTestServices(services =>
        {
            if (timeProvider is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
            }

            configureServices?.Invoke(services);

            if (remoteIpAddress is not null || mapProtectedProbe || mapTestEndpoints is not null)
            {
                services.AddSingleton<IStartupFilter>(new TestStartupFilter(remoteIpAddress, mapProtectedProbe, mapTestEndpoints));
            }
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class TestStartupFilter(IPAddress? remoteIpAddress, bool mapProtectedProbe,
        Action<IEndpointRouteBuilder>? mapTestEndpoints) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => application =>
        {
            if (remoteIpAddress is not null)
            {
                application.Use((context, forward) =>
                {
                    context.Connection.RemoteIpAddress = remoteIpAddress;
                    return forward(context);
                });
            }

            next(application);

            if (mapProtectedProbe || mapTestEndpoints is not null)
            {
                application.UseEndpoints(endpoints =>
                {
                    if (mapProtectedProbe)
                    {
                        endpoints.MapGet(ProtectedProbe, () => TypedResults.NoContent())
                            .RequireAuthorization(PermissionPolicies.For(PermissionKeys.UsersRead));
                    }
                    mapTestEndpoints?.Invoke(endpoints);
                });
            }
        };
    }
}
