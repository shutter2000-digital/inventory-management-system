using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class ReportingTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Reports = "/api/v1/reports";
    private const string BalancesReport = Reports + "/stock-balances";

    [Fact]
    public async Task BalanceTotalsCoverFilteredSetAndNeverCombineDifferentUnitsOrPendingOpening()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var firstUnit = await CreateOptionsAsync(manager, 3);
        var secondUnit = await CreateOptionsAsync(manager, 3);
        var a = await Create("a", firstUnit.Unit, "0");
        var b = await Create("b", firstUnit.Unit);
        var c = await Create("c", secondUnit.Unit);
        var pending = await Create("d", secondUnit.Unit, "0");
        await EstablishAsync(manager, director, OpeningLine(a, "0"), OpeningLine(b, "3.125"), OpeningLine(c, "7"));

        var filter = $"categoryId={firstUnit.Category}&sort=code&pageSize=1";
        var report = await GetAsync(manager, $"{BalancesReport}?{filter}");
        Assert.Equal("current", report.GetProperty("basis").GetString());
        Assert.Equal(4, report.GetProperty("totalCount").GetInt32());
        Assert.Equal("low", Assert.Single(Items(report)).GetProperty("lowStockStatus").GetString());
        var totals = report.GetProperty("unitTotals").EnumerateArray().ToDictionary(row => row.GetProperty("baseUnitId").GetGuid());
        Assert.Equal(2, totals.Count);
        Assert.Equal(3.125m, Quantity(totals[firstUnit.Unit], "available"));
        Assert.Equal(7m, Quantity(totals[secondUnit.Unit], "available"));
        var last = Assert.Single(Items(await GetAsync(manager, $"{BalancesReport}?{filter}&page=4")));
        Assert.Equal(pending.Material, last.GetProperty("materialId").GetGuid());
        Assert.Equal(JsonValueKind.Null, last.GetProperty("onHand").ValueKind);
        Assert.Equal("uninitialized", last.GetProperty("lowStockStatus").GetString());
        var low = await GetAsync(director, $"{BalancesReport}?{filter}&lowStock=low");
        Assert.Equal(a.Material, Assert.Single(Items(low)).GetProperty("materialId").GetGuid());

        async Task<Item> Create(string suffix, Guid unit, string? threshold = null)
        {
            var material = await CreateMaterialAsync(manager, new MaterialWrite($"{firstUnit.Prefix}-{suffix}",
                "Synthetic reporting material", firstUnit.Category, unit, 3, LowStockThreshold: threshold));
            return new Item(Id(material), unit);
        }
    }

    [Fact]
    public async Task UsageAndMovementReportsReconcileReservedIssueAndReusableReturn()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, director, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, material, "5");
        await PostResultAsync(manager, Delivery(material, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, material.Material, "3")])));
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(job, requirement, material.Material, "2", new IssueAlloc(reservation, "2", "0"))])));
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "1")]));

        var report = await GetAsync(manager, $"{Reports}/job-usage?jobId={job}&shortagesOnly=true&pageSize=1");
        var usage = Assert.Single(Items(report));
        Assert.Equal(material.Unit, usage.GetProperty("baseUnitId").GetGuid());
        Assert.Equal(5m, Quantity(usage, "originalApproved"));
        Assert.Equal(5m, Quantity(usage, "currentApproved"));
        Assert.Equal(2m, Quantity(usage, "grossIssued"));
        Assert.Equal(1m, Quantity(usage, "reusableReturned"));
        Assert.Equal(1m, Quantity(usage, "netIssued"));
        Assert.Equal(1m, Quantity(usage, "reserved"));
        Assert.Equal(3m, Quantity(usage, "shortage"));
        var movement = Assert.Single(Items(await GetAsync(director, $"{Reports}/movements?jobId={job}&type=reusable_return")));
        var date = movement.GetProperty("effectiveDate").GetString();
        var dated = await GetAsync(manager, $"{Reports}/movements?jobId={job}&type=reusable_return&from={date}&to={date}");
        Assert.Equal(1m, Quantity(Assert.Single(Items(dated)), "quantityDelta"));
        Assert.Empty(Items(await GetAsync(manager, $"{Reports}/job-usage?jobId={job}&pageSize=1&page=2")));
        var dashboard = await GetAsync(manager, "/api/v1/dashboard");
        Assert.Contains(dashboard.GetProperty("shortages").EnumerateArray(), item => item.GetProperty("jobId").GetGuid() == job);
    }

    [Fact]
    public async Task DiscrepancyViewsSeparateObservedCountsFromAdjustmentDecisions()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, director, 2, "10");
        var position = await GetAsync(manager, $"/api/v1/stock/balances/{item.Material}");
        using var response = await WriteAsync(manager, HttpMethod.Post, "/api/v1/stock/counts", new
        {
            materialId = item.Material,
            observedQuantity = "8.75",
            expectedPhysicalVersion = position.GetProperty("physicalVersion").GetString()
        });
        var recorded = await RequireJsonAsync(response, HttpStatusCode.Created);
        var query = $"materialId={item.Material}&pageSize=1";
        var count = Assert.Single(Items(await GetAsync(director, $"{Reports}/discrepancies/counts?{query}")));
        Assert.Equal(Id(recorded), Id(count));
        Assert.Equal(8.75m, Quantity(count, "observedQuantity"));
        Assert.Equal(10m, Quantity(count, "expectedOnHand"));
        Assert.Equal(-1.25m, Quantity(count, "difference"));
        Assert.Empty(Items(await GetAsync(director, $"{Reports}/discrepancies?{query}")));
        using var request = await WriteAsync(manager, HttpMethod.Post, "/api/v1/stock/adjustments",
            new { countId = Id(count), reason = "Synthetic discrepancy" });
        var created = await RequireJsonAsync(request, HttpStatusCode.Created);
        var pending = Assert.Single(Items(await GetAsync(director, $"{Reports}/discrepancies?{query}&status=pending")));
        Assert.Equal(Id(created), Id(pending));
        Assert.Equal(-1.25m, Quantity(pending, "quantityDelta"));
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("postingId").ValueKind);
    }

    [Fact]
    public async Task DeniesNonReportingRolesAndRejectsInvalidOrUnsupportedFilters()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var anonymous = CreateClient(host);
        foreach (var path in new[] { BalancesReport, Reports + "/movements", Reports + "/job-usage",
            Reports + "/discrepancies", Reports + "/discrepancies/counts", Reports + "/returns-waste", "/api/v1/dashboard" })
        {
            using var forbidden = await viewer.Client.GetAsync(path);
            await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "auth.forbidden");
            using var unauthorized = await anonymous.GetAsync(path);
            await AssertProblemAsync(unauthorized, HttpStatusCode.Unauthorized, "auth.required");
        }
        foreach (var path in new[] { BalancesReport + "?asOf=2026-12-01", BalancesReport + "?pageSize=101",
            Reports + "/movements?from=2026-12-08&to=2026-12-07", Reports + "/job-usage?shortagesOnly=1",
            Reports + "/job-usage?jobId=invalid", Reports + "/discrepancies?page=1&page=2",
            Reports + "/returns-waste?type=receipt", Reports + "/returns-waste?from=2026-12-08&to=2026-12-07",
            Reports + "/returns-waste?search=x", Reports + "/returns-waste?sort=quantity" })
        {
            using var invalid = await manager.Client.GetAsync(path);
            await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "request.invalid");
        }
    }
}
