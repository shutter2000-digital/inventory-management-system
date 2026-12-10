using System.Net;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobClosureTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockControlUpgradeTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Previous = "20261207063925_StockReconciliation";
    private const string Current = "20261207200209_ControlledStockDispositions";

    [Fact]
    public async Task PopulatedUpgradePreservesReturnsClosureCountsAdjustmentsAndReceipts()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        await PostResultAsync(manager, Delivery(item, "10"));
        var issue = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([UnreservedJobLine(job, requirement, item.Material, "3")])));
        var returnKey = Guid.NewGuid();
        var returnBody = new ReturnBody([new ReturnLine(issue, "1")]);
        var returned = await ReturnOkAsync(manager, returnBody, returnKey);
        await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(job, requirement, item.Material, "1")]));
        var closed = await CloseOkAsync(manager, job, "complete", CompleteFrom(await ReadinessAsync(manager, job)));

        var balance = await GetAsync(manager, $"{Balances}/{item.Material}");
        using var observed = await WriteAsync(manager, HttpMethod.Post, Stock + "/counts", new
        {
            materialId = item.Material, observedQuantity = "8",
            expectedPhysicalVersion = balance.GetProperty("physicalVersion").GetString()
        });
        var count = await RequireJsonAsync(observed, HttpStatusCode.Created);
        using var proposed = await WriteAsync(manager, HttpMethod.Post, Stock + "/adjustments", new
        {
            countId = Id(count), reason = "Verified historical discrepancy."
        });
        var adjustment = await RequireJsonAsync(proposed, HttpStatusCode.Created);
        var adjustmentPath = $"{Stock}/adjustments/{Id(adjustment)}";
        var adjustKey = Guid.NewGuid();
        var decision = new { expectedVersion = "0", reason = "Verified historical adjustment." };
        using var adjusted = await WriteAsync(approver, HttpMethod.Post, adjustmentPath + "/approve", decision, adjustKey);
        var storedAdjustment = await RequireJsonAsync(adjusted, HttpStatusCode.OK);

        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(database.Migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        Assert.Equal([Current, "20261208120000_StaffAccountReceipts", "20261208143000_ReceiptCorrections", "20261208154000_JobRequirementReductionRequests", "20261208170000_JobRequirementReductionDecisions", "20261208180000_JobWasteReplacement", "20261208200000_ExceptionalJobClosures", "20261208201000_JobOverruns", "20261208202000_JobReductionReservationReleases"], await context.Database.GetPendingMigrationsAsync());
        await using (var owner = new NpgsqlConnection(database.Migration))
        {
            await owner.OpenAsync();
            var sql = migrator.GenerateScript(Previous, options: MigrationsSqlGenerationOptions.Idempotent);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, CancellationToken.None);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, CancellationToken.None);
        }

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Equal(returned.GetRawText(), (await ReturnOkAsync(manager, returnBody, returnKey)).GetRawText());
        Assert.Equal(closed.GetProperty("closure").GetRawText(), (await ReadinessAsync(manager, job)).GetProperty("closure").GetRawText());
        Assert.Equal(count.GetRawText(), (await GetAsync(manager, $"{Stock}/counts/{Id(count)}")).GetRawText());
        using var oldReplay = await WriteAsync(approver, HttpMethod.Post, adjustmentPath + "/approve", decision, adjustKey);
        Assert.Equal(storedAdjustment.GetRawText(), (await RequireJsonAsync(oldReplay, HttpStatusCode.OK)).GetRawText());

        var requester = await CreateStaffAsync(host, StaffRoles.FactoryManager);
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO identity.stock_control_appointments
                (id, user_id, permission_key, authority_reference, appointed_at)
            VALUES (gen_random_uuid(), $1, 'stock.writeoff.request', 'Synthetic upgrade validation', statement_timestamp())
            """, requester.Id);
        using var appointed = await SignInAsync(host, StaffRoles.FactoryManager, requester);
        var current = await GetAsync(appointed, $"{Balances}/{item.Material}");
        using var pending = await WriteAsync(appointed, HttpMethod.Post, Stock + "/write-off-requests", new
        {
            materialId = item.Material, quantity = "1", expectedStockVersion = current.GetProperty("version").GetString(),
            expectedPhysicalVersion = current.GetProperty("physicalVersion").GetString(), reason = "Synthetic damage",
            inspectionNote = "Synthetic stock was segregated.", evidence = new { kind = "inspection", reference = "SYN-UPGRADE-022" }
        });
        var request = await RequireJsonAsync(pending, HttpStatusCode.Created);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(Previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, denied.SqlState);
        Assert.Contains("stock control history or appointment evidence exists", denied.MessageText);
        Assert.Equal(request.GetRawText(), (await GetAsync(appointed, pending.Headers.Location!.OriginalString)).GetRawText());
    }
}
