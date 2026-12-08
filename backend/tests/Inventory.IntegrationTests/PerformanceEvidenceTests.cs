using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Inventory.Application.Authorization;
using Xunit;
using Xunit.Abstractions;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

/// <summary>Runs only when IMS_PERF=1, because seeding the NFR-03 volume takes minutes.</summary>
public sealed class PerformanceFactAttribute : FactAttribute
{
    public PerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("IMS_PERF") != "1")
            Skip = "Opt-in NFR-03 performance evidence: set IMS_PERF=1 (see docs/testing/ims-041-evidence.md).";
    }
}

/// <summary>
/// IMS-041 / NFR-03 engineering target: 2 seconds p95 for routine reads and posts with 10 concurrent synthetic users,
/// 1,000 materials and 50,000 movements. Synthetic data only. Results are measured, never assumed.
/// </summary>
public sealed class PerformanceEvidenceTests(AuthenticationDatabaseFixture database, ITestOutputHelper output)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    private const int Materials = 1_000;
    private const int TargetMovements = 50_000;
    private const int Users = 10;
    private const int Iterations = 20;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(2);

    [PerformanceFact]
    public async Task RoutineReadsAndPostsMeetTheEngineeringP95WithTenUsersAtDeclaredVolume()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var seeding = Stopwatch.StartNew();
        var items = await SeedAsync(manager, director);
        var movements = await database.ReadScalarAsMigratorAsync<long>("SELECT count(*) FROM ims.stock_movements");
        var materialCount = await database.ReadScalarAsMigratorAsync<long>("SELECT count(*) FROM ims.materials");
        seeding.Stop();
        Assert.True(movements >= TargetMovements, $"Seeded {movements} movements; expected at least {TargetMovements}.");
        Assert.True(materialCount >= Materials);

        // Ten named accounts: six managers who post and report, two directors and two staff viewers who read.
        var roles = new[] { StaffRoles.FactoryManager, StaffRoles.FactoryManager, StaffRoles.FactoryManager,
            StaffRoles.FactoryManager, StaffRoles.FactoryManager, StaffRoles.FactoryManager,
            StaffRoles.ManagementApprover, StaffRoles.ManagementApprover, StaffRoles.StaffViewer, StaffRoles.StaffViewer };
        var users = new List<SignedIn>();
        try
        {
            foreach (var role in roles) users.Add(await SignInAsync(host, role));
            var samples = new ConcurrentBag<(string Operation, double Milliseconds)>();
            await RunAsync(users, items, warmUp: true, samples);
            samples.Clear();
            var wall = Stopwatch.StartNew();
            await RunAsync(users, items, warmUp: false, samples);
            wall.Stop();

            var postgres = await database.ReadScalarAsMigratorAsync<string>("SELECT version()");
            var report = Report(samples, movements, materialCount, seeding.Elapsed, wall.Elapsed, postgres);
            output.WriteLine(report);
            if (Environment.GetEnvironmentVariable("IMS_PERF_OUTPUT") is { Length: > 0 } path)
                await File.WriteAllTextAsync(path, report);
            foreach (var group in samples.GroupBy(sample => sample.Operation))
                Assert.True(P95(group) <= Target.TotalMilliseconds,
                    $"{group.Key} p95 {P95(group):0} ms exceeds {Target.TotalMilliseconds:0} ms.");
        }
        finally
        {
            foreach (var user in users) user.Dispose();
        }
    }

    private static async Task<Item[]> SeedAsync(SignedIn manager, SignedIn director)
    {
        var options = await CreateOptionsAsync(manager, 3);
        var items = new Item[Materials];
        await Parallel.ForAsync(0, Materials, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (index, _) =>
        {
            var created = await CreateMaterialAsync(manager, new MaterialWrite($"{options.Prefix}-{index:0000}",
                $"Synthetic load material {index:0000}", options.Category, options.Unit, 3, LowStockThreshold: "5"));
            items[index] = new Item(Id(created), options.Unit);
        });
        foreach (var batch in items.Chunk(100))
            await EstablishAsync(manager, director, [.. batch.Select(item => OpeningLine(item, "1000"))]);

        // Each receipt carries 100 lines, so (50,000 - 1,000 opening movements) / 100 receipts reach the volume.
        var receipts = (TargetMovements - Materials + 99) / 100;
        await Parallel.ForAsync(0, receipts, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (receipt, _) =>
        {
            var lines = Enumerable.Range(0, 100).Select(line => items[(receipt * 100 + line) % Materials])
                .Select(item => new ReceiptLine(item.Material, "1")).ToArray();
            await PostResultAsync(manager, new ReceiptBody($"Synthetic load delivery {receipt:00000}", lines));
        });
        return items;
    }

    private static Task RunAsync(IReadOnlyList<SignedIn> users, Item[] items, bool warmUp,
        ConcurrentBag<(string, double)> samples) =>
        Task.WhenAll(users.Select((user, index) => Task.Run(async () =>
        {
            var random = new Random(index + (warmUp ? 1_000 : 0));
            var manager = index < 6;
            var reporter = index < 8;
            for (var iteration = 0; iteration < (warmUp ? 1 : Iterations); iteration++)
            {
                var item = items[random.Next(items.Length)];
                await TimeAsync("GET stock balances (page)", () => user.Client.GetAsync("/api/v1/stock/balances?pageSize=25&sort=code"));
                await TimeAsync("GET stock balance (one material)", () => user.Client.GetAsync($"/api/v1/stock/balances/{item.Material}"));
                await TimeAsync("GET movements (material filter)",
                    () => user.Client.GetAsync($"/api/v1/stock/movements?materialId={item.Material}&pageSize=25"));
                await TimeAsync("GET movements (latest page)", () => user.Client.GetAsync("/api/v1/stock/movements?pageSize=25"));
                if (reporter)
                {
                    await TimeAsync("GET balance report with unit totals",
                        () => user.Client.GetAsync("/api/v1/reports/stock-balances?pageSize=25&lowStock=normal"));
                    await TimeAsync("GET dashboard", () => user.Client.GetAsync("/api/v1/dashboard"));
                }
                if (manager)
                    await TimeAsync("POST receipt (one line)", () => PostAsync(user, Delivery(item, "1")), HttpStatusCode.Created);
            }

            async Task TimeAsync(string operation, Func<Task<HttpResponseMessage>> send, HttpStatusCode expected = HttpStatusCode.OK)
            {
                var watch = Stopwatch.StartNew();
                using var response = await send();
                await response.Content.LoadIntoBufferAsync();
                watch.Stop();
                Assert.True(response.StatusCode == expected, $"{operation} returned {(int)response.StatusCode}.");
                samples.Add((operation, watch.Elapsed.TotalMilliseconds));
            }
        })));

    private static double P95(IEnumerable<(string, double Milliseconds)> samples) => Percentile(samples, 0.95);

    private static double Percentile(IEnumerable<(string, double Milliseconds)> samples, double rank)
    {
        // Nearest-rank percentile.
        var ordered = samples.Select(sample => sample.Milliseconds).Order().ToArray();
        return ordered[Math.Max(0, (int)Math.Ceiling(rank * ordered.Length) - 1)];
    }

    private static string Report(IEnumerable<(string Operation, double Milliseconds)> samples, long movements, long materials,
        TimeSpan seeding, TimeSpan wall, string postgres)
    {
        var all = samples.ToArray();
        var text = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        text.AppendLine(c, $"Measured {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC");
        text.AppendLine(c, $"Environment: {RuntimeInformation.OSDescription}; {Environment.ProcessorCount} logical CPUs; " +
            $"{RuntimeInformation.FrameworkDescription}; in-process ASP.NET Core test server; {postgres.Split(',')[0]} in Docker (Testcontainers).");
        text.AppendLine(c, $"Volume: {materials:N0} materials, {movements:N0} movements; {Users} concurrent users x {Iterations} iterations " +
            $"after one warm-up iteration. Seeding {seeding.TotalSeconds:0} s; measured run {wall.TotalSeconds:0.0} s; {all.Length:N0} requests.");
        text.AppendLine();
        text.AppendLine("| Operation | Requests | p50 ms | p95 ms | Max ms | Target p95 ms | Result |");
        text.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | --- |");
        foreach (var group in all.GroupBy(sample => sample.Operation).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var p95 = P95(group);
            text.AppendLine(c, $"| {group.Key} | {group.Count()} | {Percentile(group, 0.5):0} | {p95:0} | " +
                $"{group.Max(sample => sample.Milliseconds):0} | {Target.TotalMilliseconds:0} | {(p95 <= Target.TotalMilliseconds ? "Met" : "Not met")} |");
        }
        text.AppendLine(c, $"| All routine requests | {all.Length} | {Percentile(all, 0.5):0} | {P95(all):0} | " +
            $"{all.Max(sample => sample.Milliseconds):0} | {Target.TotalMilliseconds:0} | {(P95(all) <= Target.TotalMilliseconds ? "Met" : "Not met")} |");
        return text.ToString();
    }
}
