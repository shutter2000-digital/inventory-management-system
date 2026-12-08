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
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockReturnUpgradeTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string BeforeReturns = "20261206095045_JobActivationRuntime";

    [Fact]
    public async Task PopulatedPredecessorUpgradePreservesIssuesAndPopulatedDowngradeIsRejected()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, material, "3.00");
        await PostResultAsync(manager, Delivery(material, "5.00"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, material.Material, "3.00")])));
        var oldIssueBody = new IssueBody([ReservedLine(job, requirement, material.Material, "2.00", new IssueAlloc(reservation, "2.00", "0"))]);
        var oldKey = Guid.NewGuid();
        var oldIssue = await PostIssueOkAsync(manager, oldIssueBody, oldKey);
        var issue = IssueId(oldIssue);
        var original = await OriginalRowsAsync([issue]);
        var events = (await ReadEventsAsync(manager, job, reservation)).GetRawText();

        // The seeded opening, receipt, activation, reservation and issue all belong to the predecessor schema.
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(database.Migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeReturns);
        Assert.Equal(new[] { "20261206140859_StockReturns", "20261206155040_JobClosure", "20261206191202_AuditReadViews",
                "20261207063925_StockReconciliation", "20261207200209_ControlledStockDispositions", "20261208120000_StaffAccountReceipts", "20261208143000_ReceiptCorrections", "20261208154000_JobRequirementReductionRequests", "20261208170000_JobRequirementReductionDecisions", "20261208180000_JobWasteReplacement", "20261208200000_ExceptionalJobClosures", "20261208201000_JobOverruns", "20261208202000_JobReductionReservationReleases" },
            await context.Database.GetPendingMigrationsAsync());
        await using (var owner = new NpgsqlConnection(database.Migration))
        {
            await owner.OpenAsync();
            var script = migrator.GenerateScript(BeforeReturns, options: MigrationsSqlGenerationOptions.Idempotent);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, script, CancellationToken.None);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, script, CancellationToken.None);
        }

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(original, await OriginalRowsAsync([issue]));
        Assert.Equal(oldIssue.GetRawText(), (await PostIssueOkAsync(manager, oldIssueBody, oldKey)).GetRawText());
        var returned = await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "0.25")]));
        Assert.Equal("1.75", (await RequirementAsync(manager, job)).GetProperty("effectiveNetIssued").GetString());
        Assert.Equal(events, (await ReadEventsAsync(manager, job, reservation)).GetRawText());

        var rejected = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(BeforeReturns));
        Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
        Assert.Contains("committed reusable return history", rejected.MessageText);
        await migrator.MigrateAsync();
        Assert.Equal(original, await OriginalRowsAsync([issue]));
        var disposition = Assert.Single(returned.GetProperty("dispositionIds").EnumerateArray()).GetGuid();
        Assert.Equal(disposition, Id(Assert.Single(Items((await GetAsync(manager, History(issue))).GetProperty("dispositions")))));
        await AssertReconciledAsync(database, material.Material, 3.25m, 1m, 3, 5);

        foreach (var command in new[]
        {
            "UPDATE ims.issue_dispositions SET reason = 'tampered' WHERE id = $1",
            "DELETE FROM ims.issue_dispositions WHERE id = $1"
        })
        {
            var immutable = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync(command, disposition));
            Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
        }
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync("TRUNCATE ims.issue_dispositions"));
        Assert.Equal(PostgresErrorCodes.FeatureNotSupported, truncate.SqlState);
        var explicitTruncate = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync(
            "TRUNCATE ims.issue_dispositions, ims.job_waste_replacement_requests, ims.job_waste_replacement_decisions"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, explicitTruncate.SqlState);
    }

    private Task<string> OriginalRowsAsync(Guid[] issues) => database.ReadScalarAsMigratorAsync<string>(
        "SELECT jsonb_agg(to_jsonb(m) ORDER BY m.id)::text FROM ims.stock_movements m WHERE id = ANY($1)", issues);
}
