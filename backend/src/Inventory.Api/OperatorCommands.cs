using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Api;

internal static class OperatorCommands
{
    internal static bool Recognizes(string argument) => argument is
        "--migrate" or "--bootstrap-admin" or "--check-runtime-config" or "--check-migration-config";

    internal static async Task<int> RunAsync(string command)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        var configuration = builder.Configuration;

        try
        {
            switch (command)
            {
                case "--check-runtime-config":
                    _ = RequireRuntime(configuration);
                    Console.WriteLine("Runtime database configuration is valid.");
                    return 0;
                case "--check-migration-config":
                    _ = DatabaseConnections.Migrations(configuration);
                    Console.WriteLine("Migration database configuration is valid.");
                    return 0;
                case "--migrate":
                    await InventoryPersistence.ApplyMigrationsAsync(DatabaseConnections.Migrations(configuration));
                    Console.WriteLine("Database migrations are up to date.");
                    return 0;
                case "--bootstrap-admin":
                    return await BootstrapAsync(builder);
                default:
                    return Fail("Unknown operator command.");
            }
        }
        catch (DatabaseConfigurationException error)
        {
            return Fail(error.Message);
        }
        catch (Exception error) when (error is NpgsqlException or DbUpdateException or TimeoutException
            or InvalidOperationException)
        {
            return Fail("The database operation failed. Check network access, migration state, and the configured role's privileges.");
        }
    }

    private static async Task<int> BootstrapAsync(WebApplicationBuilder builder)
    {
        var connectionString = RequireRuntime(builder.Configuration);
        builder.Services.AddInventoryPersistence(_ => connectionString);
        builder.Services.AddInventoryIdentity();
        await using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var settings = builder.Configuration.GetSection("Identity:Bootstrap");
        var result = await scope.ServiceProvider.GetRequiredService<AdminBootstrap>().RunAsync(
            new AdminBootstrapOptions(settings["Username"], settings["DisplayName"], settings["Password"]),
            CancellationToken.None);

        switch (result)
        {
            case AdminBootstrapResult.Provisioned:
                Console.WriteLine("The initial System Administrator was provisioned and must change the temporary password.");
                return 0;
            case AdminBootstrapResult.AlreadyProvisioned:
                Console.WriteLine("The initial System Administrator was already provisioned.");
                return 0;
            case AdminBootstrapResult.InvalidConfiguration:
                return Fail("Supply a valid username, display name, and temporary password in the Identity bootstrap configuration.");
            case AdminBootstrapResult.AdministratorAlreadyExists:
                return Fail("Bootstrap was refused because an initial administrator or administrator grant already exists.");
            case AdminBootstrapResult.UsernameExists:
                return Fail("Bootstrap was refused because the requested username already exists.");
            default:
                return Fail("Identity rejected the bootstrap request. Check the username and Identity password requirements.");
        }
    }

    private static string RequireRuntime(IConfiguration configuration) =>
        DatabaseConnections.Runtime(configuration)
        ?? throw new DatabaseConfigurationException(
            "Set ConnectionStrings__InventoryRuntime or DATABASE_URL to configure the runtime database.");

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
