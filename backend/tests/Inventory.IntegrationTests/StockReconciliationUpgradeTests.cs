using System.Net;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockReconciliationUpgradeTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string BeforeReconciliation = "20261206191202_AuditReadViews";

    [Fact]
    public async Task UpgradePreservesExistingReceiptAndCannotDiscardCountEvidence()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(database.Migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();

        var item = await EstablishWithReceiptAsync(manager, director, 2, "0.00");
        var receiptBody = Delivery(item, "10.00");
        var receiptKey = Guid.NewGuid();
        var receipt = await PostResultAsync(manager, receiptBody, receiptKey);
        var postingPath = $"{Postings}/{PostingId(receipt)}";
        var postingBefore = await GetAsync(manager, postingPath);

        // The fixture starts at the current schema. Roll back the empty reconciliation tables to test the populated predecessor.
        await migrator.MigrateAsync(BeforeReconciliation);
        Assert.Equal(["20261207063925_StockReconciliation", "20261207200209_ControlledStockDispositions", "20261208120000_StaffAccountReceipts", "20261208143000_ReceiptCorrections", "20261208154000_JobRequirementReductionRequests", "20261208170000_JobRequirementReductionDecisions", "20261208180000_JobWasteReplacement", "20261208200000_ExceptionalJobClosures", "20261208201000_JobOverruns", "20261208202000_JobReductionReservationReleases"],
            await context.Database.GetPendingMigrationsAsync());

        await using (var owner = new NpgsqlConnection(database.Migration))
        {
            await owner.OpenAsync();
            var sql = migrator.GenerateScript(BeforeReconciliation, options: MigrationsSqlGenerationOptions.Idempotent);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, CancellationToken.None);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, CancellationToken.None);
        }
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());

        Assert.Equal(receipt.GetRawText(), (await PostResultAsync(manager, receiptBody, receiptKey)).GetRawText());
        Assert.Equal(postingBefore.GetRawText(), (await GetAsync(manager, postingPath)).GetRawText());
        var balance = await GetAsync(manager, $"{Balances}/{item.Material}");
        Assert.Equal("1", balance.GetProperty("physicalVersion").GetString());
        var countPath = Stock + "/counts";
        using var countResponse = await WriteAsync(manager, HttpMethod.Post, countPath, new
        {
            materialId = item.Material,
            observedQuantity = "8.25",
            expectedPhysicalVersion = "1"
        });
        var count = await RequireJsonAsync(countResponse, HttpStatusCode.Created);
        countPath += $"/{count.GetProperty("id").GetGuid()}";

        var blocked = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(BeforeReconciliation));
        Assert.Equal(PostgresErrorCodes.CheckViolation, blocked.SqlState);
        Assert.Contains("stock reconciliation history exists", blocked.MessageText);
        await migrator.MigrateAsync();
        Assert.Equal(count.GetRawText(), (await GetAsync(manager, countPath)).GetRawText());
        await AssertReconciledAsync(database, item.Material, onHand: 10m, reserved: 0m, physicalVersion: 1, version: 2);
        Assert.Equal(postingBefore.GetRawText(), (await GetAsync(manager, postingPath)).GetRawText());
    }
}
