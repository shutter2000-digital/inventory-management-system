#:project ../backend/src/Inventory.Infrastructure/Inventory.Infrastructure.csproj
#:property PublishAot=false

using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

if (args.Length != 2 || (!args[0].Equals("Neon", StringComparison.OrdinalIgnoreCase)
    && !args[0].Equals("Local", StringComparison.OrdinalIgnoreCase)))
{
    return Fail("Choose Neon or Local through seed-test-accounts.ps1.");
}

(string Username, string DisplayName, string Role)[] accounts =
[
    ("ims-demo-admin", "Demo System Administrator", InventoryRoleCodes.SystemAdmin),
    ("ims-demo-factory-manager", "Demo Factory Manager", InventoryRoleCodes.FactoryManager),
    ("ims-demo-management-approver", "Demo Management Approver", InventoryRoleCodes.ManagementApprover),
    ("ims-demo-staff-viewer", "Demo Staff Viewer", InventoryRoleCodes.StaffViewer),
    ("ims-demo-operational-viewer", "Demo Operational Viewer", InventoryRoleCodes.OperationalViewer)
];

try
{
    var isNeon = args[0].Equals("Neon", StringComparison.OrdinalIgnoreCase);
    var settings = new ConfigurationBuilder().AddEnvironmentVariables("IMS_SEED_").Build();
    var connection = isNeon ? NeonConnection(settings) : LocalConnection(settings);
    var branch = isNeon ? settings["NEON_BRANCH_ID"] : null;
    if (isNeon && (branch is null || !Regex.IsMatch(branch, @"\Abr-[a-z0-9-]+\z")))
    {
        return Fail("Set IMS_NEON_SEED_BRANCH_ID to the approved Neon development branch ID before seeding.");
    }

    var services = new ServiceCollection();
    services.AddLogging();
    services.AddInventoryPersistence(_ => connection.ConnectionString);
    services.AddInventoryIdentity();
    await using var provider = services.BuildServiceProvider();
    await using var scope = provider.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();

    if (branch is not null)
    {
        // Keep the validated direct connection open for the migrations check and seed transaction.
        await database.Database.OpenConnectionAsync();
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT current_setting('neon.branch_id', true)";
        if (await command.ExecuteScalarAsync() is not string actualBranch || actualBranch != branch)
        {
            return Fail("The connected Neon branch does not match IMS_NEON_SEED_BRANCH_ID. Use the runtime connection for the approved development branch.");
        }
    }

    if ((await database.Database.GetPendingMigrationsAsync()).Any())
    {
        return Fail("Database migrations are pending. Apply migrations to the selected development database before seeding test accounts.");
    }

    await using var transaction = await database.Database.BeginTransactionAsync();
    await SecurityCoordination.LockAsync(database, CancellationToken.None);
    var existing = await database.Users.Select(user => new { user.Id, user.UserName })
        .Take(accounts.Length + 1).ToArrayAsync();
    if (existing.Length > 0)
    {
        if (existing.Length != accounts.Length)
        {
            return Fail("Use a dedicated test database. This database already contains staff accounts.");
        }

        var memberships = await (
            from link in database.UserRoles
            join role in database.Roles on link.RoleId equals role.Id
            select new { link.UserId, role.Name }
        ).ToArrayAsync();
        var rolesByUser = memberships.ToLookup(role => role.UserId, role => role.Name);
        foreach (var account in accounts)
        {
            var user = existing.SingleOrDefault(candidate => candidate.UserName == account.Username);
            if (user is null || !rolesByUser[user.Id].SequenceEqual([account.Role]))
            {
                return Fail("Use a dedicated test database. The existing accounts differ from the demo role set.");
            }
        }

        Console.WriteLine("All five demo accounts already exist. Use their existing credentials.");
        return 0;
    }

    var credentials = new List<(string Username, string Role, string Password)>();
    foreach (var account in accounts)
    {
        var password = "Demo!1a-" + RandomNumberGenerator.GetHexString(40, lowercase: true);
        var user = new InventoryUser
        {
            Id = Guid.NewGuid(),
            UserName = account.Username,
            DisplayName = account.DisplayName,
            IsActive = true,
            MustChangePassword = false
        };
        if (!(await users.CreateAsync(user, password)).Succeeded
            || !(await users.AddToRoleAsync(user, account.Role)).Succeeded)
        {
            return Fail($"Identity rejected the demo account for {account.Role}. Check the Identity schema and role seeds.");
        }

        credentials.Add((account.Username, account.Role, password));
    }

    // Write the credentials before committing so a local file failure leaves no seeded accounts.
    var directory = Directory.CreateDirectory(args[1]);
    var target = branch ?? $"{connection.Database}-{connection.Port}";
    var filename = $"{target}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.md";
    var path = Path.Combine(directory.FullName, filename);
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
    if (!OperatingSystem.IsWindows())
    {
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    }

    await using (var writer = new StreamWriter(path, options))
    {
        await writer.WriteLineAsync($"# IMS demo accounts ({target})");
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("| Username | Role | Password |");
        await writer.WriteLineAsync("| --- | --- | --- |");
        foreach (var (username, role, password) in credentials)
        {
            await writer.WriteLineAsync($"| `{username}` | `{role}` | `{password}` |");
        }
    }

    await transaction.CommitAsync();
    Console.WriteLine($"Seeded five demo accounts in {target}. Credentials saved to {path}");
    return 0;
}
catch (DatabaseConfigurationException error)
{
    return Fail(error.Message);
}
catch (Exception error) when (error is NpgsqlException or DbUpdateException or TimeoutException or InvalidOperationException)
{
    return Fail("Could not seed the selected database. Check network access, migrations, and the runtime credential.");
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException)
{
    return Fail("Could not save the local credentials file. Check write access to private/dev/test-accounts.");
}

static NpgsqlConnectionStringBuilder NeonConnection(IConfiguration settings)
{
    var resolved = DatabaseConnections.Runtime(settings) ?? throw new DatabaseConfigurationException(
        "Set ConnectionStrings__InventoryRuntime or DATABASE_URL for the migrated Neon development branch.");
    var connection = new NpgsqlConnectionStringBuilder(resolved);
    var host = connection.Host!.Split(':', 2)[0].TrimEnd('.');
    if (!host.EndsWith(".neon.tech", StringComparison.OrdinalIgnoreCase) || connection.SslMode != SslMode.VerifyFull)
    {
        throw new DatabaseConfigurationException("Use a direct Neon runtime connection for the approved development branch.");
    }

    return connection;
}

static NpgsqlConnectionStringBuilder LocalConnection(IConfiguration settings)
{
    var name = settings["LOCAL_DATABASE"];
    var password = settings["LOCAL_PASSWORD"];
    if (name is null || !Regex.IsMatch(name, @"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,62}\z")
        || !int.TryParse(settings["LOCAL_PORT"], out var port) || port is < 1 or > 65535
        || string.IsNullOrWhiteSpace(password))
    {
        throw new DatabaseConfigurationException("Set IMS_POSTGRES_RUNTIME_PASSWORD and valid local PostgreSQL settings to seed the migrated local database.");
    }

    return new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1",
        Port = port,
        Database = name,
        Username = "ims_runtime",
        Password = password,
        Timeout = 5,
        CommandTimeout = 10,
        GssEncryptionMode = GssEncryptionMode.Disable
    };
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
