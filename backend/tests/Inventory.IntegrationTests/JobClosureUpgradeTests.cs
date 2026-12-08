using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobClosureTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobClosureUpgradeTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string BeforeClosure = "20261206140859_StockReturns";

    [Fact]
    public async Task PopulatedReturnBaselineUpgradesTwicePreservesHistoryAndBlocksPopulatedDowngrade()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "4.00");
        await PostResultAsync(manager, Delivery(item, "10.00"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "4.00")])));
        var issueBody = new IssueBody([ReservedLine(job, requirement, item.Material, "4.00", new IssueAlloc(reservation, "4.00", "0"))]);
        var issueKey = Guid.NewGuid();
        var issued = await PostIssueOkAsync(manager, issueBody, issueKey);
        var issue = IssueId(issued);
        var returnKey = Guid.NewGuid();
        var returnBody = new ReturnBody([new ReturnLine(issue, "1.00")]);
        var returned = await ReturnOkAsync(manager, returnBody, returnKey);
        var dispositionBefore = (await GetAsync(manager, History(issue))).GetRawText();
        var reservationBefore = (await ReadEventsAsync(manager, job, reservation)).GetRawText();

        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(database.Migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        // The populated rows all use the predecessor schema. Verify rollback of the empty new table, then reapply idempotently.
        await migrator.MigrateAsync(BeforeClosure);
        Assert.Equal(new[] { "20261206155040_JobClosure", "20261206191202_AuditReadViews", "20261207063925_StockReconciliation",
                "20261207200209_ControlledStockDispositions", "20261208120000_StaffAccountReceipts", "20261208143000_ReceiptCorrections", "20261208154000_JobRequirementReductionRequests", "20261208170000_JobRequirementReductionDecisions", "20261208180000_JobWasteReplacement", "20261208200000_ExceptionalJobClosures", "20261208201000_JobOverruns", "20261208202000_JobReductionReservationReleases" },
            await context.Database.GetPendingMigrationsAsync());
        await using (var owner = new NpgsqlConnection(database.Migration))
        {
            await owner.OpenAsync();
            var sql = migrator.GenerateScript(BeforeClosure, options: MigrationsSqlGenerationOptions.Idempotent);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, CancellationToken.None);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, CancellationToken.None);
        }
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(issued.GetRawText(), (await PostIssueOkAsync(manager, issueBody, issueKey)).GetRawText());
        Assert.Equal(returned.GetRawText(), (await ReturnOkAsync(manager, returnBody, returnKey)).GetRawText());
        Assert.Equal(dispositionBefore, (await GetAsync(manager, History(issue))).GetRawText());
        Assert.Equal(reservationBefore, (await ReadEventsAsync(manager, job, reservation)).GetRawText());

        await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(job, requirement, item.Material, "1.00")]));
        var complete = await CloseOkAsync(manager, job, "complete", CompleteFrom(await ReadinessAsync(manager, job)));
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(BeforeClosure));
        Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
        Assert.Contains("committed job closure evidence", rejected.MessageText);
        await migrator.MigrateAsync();
        Assert.Equal(complete.GetProperty("closure").GetRawText(), (await ReadinessAsync(manager, job)).GetProperty("closure").GetRawText());
        Assert.Equal(dispositionBefore, (await GetAsync(manager, History(issue))).GetRawText());
    }
}
