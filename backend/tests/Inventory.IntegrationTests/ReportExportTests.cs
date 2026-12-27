using System.Net;
using System.Text;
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

public sealed class ReportExportTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Reports = "/api/v1/reports";

    [Fact]
    public async Task BalanceExportIsSpreadsheetSafeUsesReportFiltersAndIsAudited()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var options = await CreateOptionsAsync(manager, 3);
        var formula = await CreateMaterialAsync(manager, new MaterialWrite($"{options.Prefix}-a",
            "=HYPERLINK(\"synthetic\"), quoted", options.Category, options.Unit, 3));
        var plain = await CreateMaterialAsync(manager, new MaterialWrite($"{options.Prefix}-b",
            "Synthetic export material", options.Category, options.Unit, 3));
        await EstablishAsync(manager, director, OpeningLine(new Item(Id(formula), options.Unit), "2.5"),
            OpeningLine(new Item(Id(plain), options.Unit), "4"));

        // Paging is ignored: every filtered row is exported.
        var csv = await ExportAsync(manager, $"{Reports}/stock-balances/export?categoryId={options.Category}&sort=code&pageSize=1&page=2",
            "stock-balances");
        var lines = csv.Split("\r\n");
        Assert.StartsWith("Code,Material,Category,Unit,", lines[0]);
        Assert.Equal(4, lines.Length); // header, two rows, trailing line break
        Assert.Equal("", lines[^1]);
        Assert.Contains("\"'=HYPERLINK(\"\"synthetic\"\"), quoted\"", lines[1]);
        Assert.Contains(",2.5,", lines[1]);
        Assert.Contains("Synthetic export material", lines[2]);

        var audit = Assert.Single(await database.AuditAsync(manager.Staff.Id), row => row.Action == "report.exported");
        using var evidence = JsonDocument.Parse(audit.Json);
        Assert.Equal("report", evidence.RootElement.GetProperty("target_type").GetString());
        Assert.Equal("stock-balances", evidence.RootElement.GetProperty("target_id").GetString());
        using var after = JsonDocument.Parse(evidence.RootElement.GetProperty("after_data").ToString());
        Assert.Equal(2, after.RootElement.GetProperty("rows").GetInt32());
        var filters = after.RootElement.GetProperty("filters");
        Assert.Equal(options.Category.ToString(), filters.GetProperty("categoryId").GetString());
        Assert.False(filters.TryGetProperty("page", out _));
    }

    [Fact]
    public async Task UsageMovementAndReturnsExportsMatchTheirReportsWithoutPrivateText()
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

        var usage = (await ExportAsync(director, $"{Reports}/job-usage/export?jobId={job}", "job-usage")).Split("\r\n");
        Assert.Equal("Job ID,Job status,Material code,Unit,Original approved,Current approved,Gross issued,Reusable returns,"
            + "Net issued,Post-issue waste,Reserved,Active shortage,Replacement issued,Replacement returned,Overrun issued,Overrun returned", usage[0]);
        Assert.Equal(3, usage.Length);
        Assert.EndsWith(",5,5,2,1,1,0,1,3,0,0,0,0", usage[1]);

        var movements = (await ExportAsync(manager, $"{Reports}/movements/export?jobId={job}&type=reusable_return", "movements"))
            .Split("\r\n");
        Assert.Equal(3, movements.Length);
        Assert.Contains(",reusable_return,1,", movements[1]);

        var returns = (await ExportAsync(manager, $"{Reports}/returns-waste/export?materialId={material.Material}", "returns-waste"))
            .Split("\r\n");
        Assert.Equal("Effective date,Recorded (UTC),Type,Stock effect,Material code,Material,Quantity,Unit,Job ID,Job reference,"
            + "Source issue movement ID", returns[0]);
        Assert.Equal(3, returns.Length);
        Assert.Contains(",reusable_return,increase,", returns[1]);
        Assert.Contains(job.ToString(), returns[1]);

        // A negative quantity is a number, not a formula, so it is not prefixed.
        var issued = (await ExportAsync(manager, $"{Reports}/movements/export?jobId={job}&type=issue", "movements")).Split("\r\n");
        Assert.Contains(",issue,-2,", issued[1]);

        var actions = (await database.AuditAsync(manager.Staff.Id)).Count(row => row.Action == "report.exported");
        Assert.Equal(3, actions);
    }

    [Fact]
    public async Task ExportsAreDeniedWithoutReportingAccessAndRejectInvalidFiltersWithoutAudit()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var anonymous = CreateClient(host);
        string[] exports = ["stock-balances", "movements", "job-usage", "returns-waste"];
        foreach (var report in exports)
        {
            var path = $"{Reports}/{report}/export";
            using var forbidden = await viewer.Client.GetAsync(path);
            await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "auth.forbidden");
            using var unauthorized = await anonymous.GetAsync(path);
            await AssertProblemAsync(unauthorized, HttpStatusCode.Unauthorized, "auth.required");
        }
        foreach (var path in new[] { "stock-balances/export?asOf=2026-12-01", "movements/export?from=2026-12-08&to=2026-12-07",
            "job-usage/export?shortagesOnly=1", "returns-waste/export?type=receipt", "returns-waste/export?search=x" })
        {
            using var invalid = await manager.Client.GetAsync($"{Reports}/{path}");
            await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "request.invalid");
        }
        Assert.DoesNotContain(await database.AuditAsync(manager.Staff.Id), row => row.Action == "report.exported");
        Assert.DoesNotContain(await database.AuditAsync(viewer.Staff.Id), row => row.Action == "report.exported");
    }

    private static async Task<string> ExportAsync(SignedIn actor, string url, string reportKey)
    {
        using var response = await actor.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith($"ims-{reportKey}-", response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }
}
