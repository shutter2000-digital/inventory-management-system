using System.Diagnostics;
using System.Net;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Testcontainers.PostgreSql;
using Xunit;
using Xunit.Abstractions;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReceiptTests;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class BackupRestoreTests(AuthenticationDatabaseFixture source, ITestOutputHelper output)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task IsolatedRestorePreservesLedgerReservationsPermissionsAndReplay()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        await using var host = source.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var reviewer = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, reviewer, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, material, "3");
        var key = Guid.NewGuid();
        var delivery = Delivery(material, "10");
        var original = await PostResultAsync(manager, delivery, key);
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, material.Material, "3")])));
        await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(job, requirement, material.Material, "2", new IssueAlloc(reservation, "2", "0"))]));

        await source.Container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "backup.sh"), ct),
            "/tmp/backup.sh", ct: ct);
        var backupStarted = DateTimeOffset.UtcNow;
        var directory = await RunAsync(source.Container, ct, "env", "PGDATABASE=ims_test", "PGUSER=ims_migrator",
            "sh", "/tmp/backup.sh", "/tmp");
        Assert.StartsWith("/tmp/ims-", directory);
        var dump = await source.Container.ReadFileAsync(directory + "/inventory.dump", ct);
        var checksum = await source.Container.ReadFileAsync(directory + "/SHA256SUMS", ct);
        var backupFinished = DateTimeOffset.UtcNow;

        // A later receipt must be absent on the restored target. No existing database can be selected.
        var laterKey = Guid.NewGuid();
        await PostResultAsync(manager, Delivery(material, "5"), laterKey);
        var incident = DateTimeOffset.UtcNow;
        var recovery = Stopwatch.StartNew();
        var target = new AuthenticationDatabaseFixture();
        try
        {
            await target.StartEmptyAsync(ct);
            await target.Container.CopyAsync(dump, "/tmp/inventory.dump", ct: ct);
            await target.Container.CopyAsync(checksum, "/tmp/SHA256SUMS", ct: ct);
            await RunAsync(target.Container, ct, "sh", "-ec", "cd /tmp && sha256sum --check SHA256SUMS");
            await RunAsync(target.Container, ct, "pg_restore", "--exit-on-error", "--single-transaction",
                "-U", "ims_test_admin", "-d", "ims_test", "/tmp/inventory.dump");
            await using var restored = target.CreateHost();
            using var renewed = await SignInAsync(restored, StaffRoles.FactoryManager, manager.Staff);
            using var ready = await renewed.Client.GetAsync("/health/ready", ct);
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            var serviceReady = DateTimeOffset.UtcNow;
            Assert.False(await target.ReadScalarAsMigratorAsync<bool>("""
                SELECT has_table_privilege('ims_runtime','ims.stock_movements','UPDATE,DELETE,TRUNCATE')
                """));
            await AssertGetProblemAsync(renewed, Operations + laterKey, HttpStatusCode.NotFound, "resource.notFound");
            using var other = await SignInAsync(restored, StaffRoles.ManagementApprover, reviewer.Staff);
            await AssertGetProblemAsync(other, Operations + key, HttpStatusCode.NotFound, "resource.notFound");
            using var retry = await PostAsync(renewed, delivery, key);
            Assert.Equal("true", Assert.Single(retry.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(original.GetRawText(), (await RequireJsonAsync(retry, HttpStatusCode.Created)).GetRawText());
            await AssertCommittedAsync(target, key, 1);
            await AssertReconciledAsync(target, material.Material, 8, 1, physicalVersion: 2, version: 4);
            Assert.True(await target.ReadScalarAsMigratorAsync<bool>("""
                SELECT p.on_hand = (SELECT sum(quantity_delta) FROM ims.stock_movements WHERE material_id = p.material_id)
                  AND p.reserved = (SELECT sum(CASE WHEN e.kind = 'allocated' THEN e.quantity ELSE -e.quantity END)
                    FROM ims.reservations r JOIN ims.reservation_events e ON e.reservation_id = r.id
                    WHERE r.material_id = p.material_id)
                FROM ims.stock_positions p WHERE material_id = $1
                """, material.Material));
            recovery.Stop();
            var age = incident - backupStarted;
            output.WriteLine($"Backup {backupStarted:O} to {backupFinished:O}, {dump.Length} bytes. Incident {incident:O}. " +
                $"Ready {serviceReady:O}. Verified {DateTimeOffset.UtcNow:O}. Backup age {age}. Recovery {recovery.Elapsed}.");
            Assert.InRange(age, TimeSpan.Zero, TimeSpan.FromHours(24));
            Assert.True(recovery.Elapsed <= TimeSpan.FromHours(4));
        }
        finally
        {
            await target.DisposeAsync();
        }
    }

    private static async Task<string> RunAsync(PostgreSqlContainer container, CancellationToken ct, params string[] command)
    {
        var result = await container.ExecAsync(command, ct);
        Assert.True(result.ExitCode == 0, result.Stderr);
        return result.Stdout.Trim();
    }
}
