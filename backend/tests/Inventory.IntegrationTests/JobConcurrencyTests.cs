using System.Data.Common;
using System.Net;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobConcurrencyTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string LockPosition = "SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE";
    private const string LockJob = "SELECT id FROM ims.jobs WHERE id = $1 FOR NO KEY UPDATE";
    private const string LockAccount = "SELECT id FROM identity.users WHERE id = $1 FOR NO KEY UPDATE";

    [Fact]
    public async Task EquivalentReferencesAcrossActorsRaceAtTheUniqueDatabaseKey()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await CreateItemAsync(a);
        var first = NewDraft(new DraftLine(material.Material, "1"));
        first = first with { JobCardReference = first.JobCardReference + "-é" };
        var second = first with { JobCardReference = " " + first.JobCardReference[..^1].ToUpperInvariant() + "E\u0301 " };
        var leftKey = Guid.NewGuid();
        var rightKey = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockPosition, material.Material);
        var left = CreateAsync(a, first, leftKey);
        var right = CreateAsync(b, second, rightKey);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var result1 = await left;
        using var result2 = await right;
        Assert.Single(new[] { result1, result2 }, reply => reply.StatusCode == HttpStatusCode.Created);
        var rejected = Assert.Single(new[] { result1, result2 }, reply => reply.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(rejected, HttpStatusCode.Conflict, "job.duplicateReference");
        await AssertNoReceiptAsync(database, ReferenceEquals(rejected, result1) ? leftKey : rightKey);
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.jobs WHERE external_reference_key = $1", first.JobCardReference.ToUpperInvariant()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSameActorClaimsReplayOnceOrRejectChangedPayload(bool change)
    {
        await using var host = database.CreateHost();
        using var actor = await SignInAsync(host, StaffRoles.FactoryManager);
        using var secondSession = await SignInAsync(host, StaffRoles.FactoryManager, actor.Staff);
        var material = await CreateItemAsync(actor);
        var draft = NewDraft(new DraftLine(material.Material, "1"));
        var key = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockPosition, material.Material);
        var first = CreateAsync(actor, draft, key);
        Task<HttpResponseMessage> second;
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
            var input = change ? draft with { Title = "Synthetic alternate title" } : draft;
            second = CreateAsync(secondSession, input, key);
            await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var original = await first;
        using var competing = await second;
        var committed = await RequireJsonAsync(original, HttpStatusCode.Created);
        if (change)
            await AssertProblemAsync(competing, HttpStatusCode.Conflict, "operation.keyConflict");
        else
        {
            Assert.Equal("true", Assert.Single(competing.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(committed.GetRawText(), (await RequireJsonAsync(competing, HttpStatusCode.Created)).GetRawText());
        }
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.job_requirement_revisions WHERE job_id = $1", JobId(committed)));
    }

    [Fact]
    public async Task LocksJobBeforePositionsAndRestartsDiscoveryWhenACompetingEditAddsAMaterial()
    {
        var observer = new DiscoveryObserver();
        await using var host = database.CreateHost();
        await using var observedHost = database.CreateHost(configureServices: services =>
            services.ConfigureDbContext<InventoryDbContext>(options => options.AddInterceptors(observer)));
        using var first = await SignInAsync(host, StaffRoles.FactoryManager);
        using var second = await SignInAsync(observedHost, StaffRoles.ManagementApprover);
        var a = await CreateItemAsync(first);
        var b = await CreateItemAsync(first);
        var id = JobId(await CreateDraftAsync(first, NewDraft(new DraftLine(a.Material, "1"))));
        var rejectedKey = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockPosition, a.Material);
        var add = EditAsync(first, id, b.Material, new Edit("2", "0", null));
        Task<HttpResponseMessage> change;
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
            await AssertLockedAsync(LockJob, id);
            change = EditAsync(second, id, a.Material, new Edit("3", "0", "1"), rejectedKey);
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 1);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var applied = await add;
        using var rejected = await change;
        var result = await RequireJsonAsync(applied, HttpStatusCode.OK);
        Assert.Equal(2, Summary(result).GetProperty("requirementCount").GetInt32());
        await AssertProblemAsync(rejected, HttpStatusCode.Conflict, "resource.staleVersion");
        Assert.Equal(4, observer.Reads);
        await AssertNoReceiptAsync(database, rejectedKey);
        Assert.Equal(2L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.job_requirement_revisions WHERE job_id = $1", id));
    }

    [Fact]
    public async Task RealMultiJobLockAcquisitionUsesUuidOrderBeforeAnyMaterial()
    {
        await using var host = database.CreateHost();
        using var actor = await SignInAsync(host, StaffRoles.FactoryManager);
        var material = await CreateItemAsync(actor);
        var ids = new[]
        {
            JobId(await CreateDraftAsync(actor, NewDraft())),
            JobId(await CreateDraftAsync(actor, NewDraft()))
        }.Order().ToArray();
        await using var barrier = await HoldAsync(LockJob, ids[1]);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<IStockWriter>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var acquiring = writer.LockAsync(new StockLockPlan([material.Material], [ids[1], ids[0], ids[1]]), default);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 1);
            await AssertLockedAsync(LockJob, ids[0]);
            await using var independentPosition = await HoldAsync(LockPosition + " NOWAIT", material.Material);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        var locked = await acquiring;
        Assert.Null(locked.Failure);
        Assert.Equal(ids, locked.Jobs.Select(job => job.Id));
        Assert.Equal(material.Material, Assert.Single(locked.Positions).MaterialId);
        await transaction.RollbackAsync();
        await AssertPositionAsync(database, material, opened: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CatalogueArchiveAndPrecisionChangesAreRecheckedAfterWaitingForThePosition(bool archive)
    {
        await using var host = database.CreateHost();
        using var catalogue = await SignInAsync(host, StaffRoles.FactoryManager);
        using var planner = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await CreateItemAsync(catalogue, precision: 2);
        var current = await GetAsync(catalogue, $"{Materials}/{material.Material}");
        var key = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockPosition, material.Material);
        var update = archive
            ? WriteAsync(catalogue, HttpMethod.Post, $"{Materials}/{material.Material}/archive",
                new { expectedVersion = "0", reason = "Synthetic archive" })
            : WriteAsync(catalogue, HttpMethod.Put, $"{Materials}/{material.Material}", new
            {
                code = current.GetProperty("code").GetString(), name = current.GetProperty("name").GetString(),
                categoryId = current.GetProperty("categoryId").GetGuid(), baseUnitId = material.Unit, quantityPrecision = 0,
                expectedVersion = "0", lowStockThreshold = (string?)null, notes = (string?)null
            });
        Task<HttpResponseMessage> create;
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
            create = CreateAsync(planner, NewDraft(new DraftLine(material.Material, "1.25")), key);
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var changed = await update;
        await RequireJsonAsync(changed, HttpStatusCode.OK);
        using var rejected = await create;
        await AssertProblemAsync(rejected, archive ? HttpStatusCode.Conflict : HttpStatusCode.UnprocessableEntity,
            archive ? "job.materialInactive" : "quantity.precision");
        await AssertNoReceiptAsync(database, key);
        await AssertPositionAsync(database, material, opened: false);
    }

    [Fact]
    public async Task RevocationWhileWaitingForAccountLockPreventsDraftChanges()
    {
        await using var host = database.CreateHost();
        using var actor = await SignInAsync(host, StaffRoles.FactoryManager);
        var material = await CreateItemAsync(actor);
        var id = JobId(await CreateDraftAsync(actor, NewDraft(new DraftLine(material.Material, "1"))));
        var key = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockAccount, actor.Staff.Id);
        var edit = EditAsync(actor, id, material.Material, new Edit("2", "0", "1"), key);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
            await database.ExecuteAsMigratorAsync("""
                DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.update'
                    AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                """);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }
        try
        {
            using var rejected = await edit;
            await AssertProblemAsync(rejected, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertNoReceiptAsync(database, key);
            Assert.Equal("0", Summary(await GetAsync(actor, $"{Jobs}/{id}")).GetProperty("version").GetString());
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.update' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    private async Task<HeldRow> HoldAsync(string sql, Guid id)
    {
        var connection = new NpgsqlConnection(database.Runtime);
        try
        {
            await connection.OpenAsync();
            var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue(id);
            Assert.Equal(id, await command.ExecuteScalarAsync());
            return new HeldRow(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task AssertLockedAsync(string sql, Guid id)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var unexpected = await HoldAsync(sql + " NOWAIT", id);
        });
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }

    private async Task WaitForBlockedAsync(int blockerPid, string queryFragment, long minimum)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var monitor = new NpgsqlConnection(database.Runtime);
        await monitor.OpenAsync(timeout.Token);
        await using var command = new NpgsqlCommand("""
            WITH RECURSIVE waits(pid) AS (
                SELECT $1::integer
                UNION
                SELECT activity.pid FROM waits JOIN pg_catalog.pg_stat_activity AS activity
                    ON waits.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                    WHERE activity.datname = current_database()
            )
            SELECT count(*) FROM waits JOIN pg_catalog.pg_stat_activity USING (pid)
            WHERE pid <> $1 AND strpos(query, $2) > 0
            """, monitor);
        command.Parameters.AddWithValue(blockerPid);
        command.Parameters.AddWithValue(queryFragment);
        while (Assert.IsType<long>(await command.ExecuteScalarAsync(timeout.Token)) < minimum)
            await Task.Delay(20, timeout.Token);
    }

    private sealed class HeldRow(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public int Pid { get; } = connection.ProcessID;
        public Task ReleaseAsync() => transaction.RollbackAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class DiscoveryObserver : DbCommandInterceptor
    {
        private int reads;
        public int Reads => Volatile.Read(ref reads);

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            // DiscoverMaterialsAsync is the only query rooted in jobs that joins the current revision lines.
            if (command.CommandText.Contains("FROM ims.jobs AS", StringComparison.Ordinal) &&
                command.CommandText.Contains("JOIN ims.job_requirement_revision_lines", StringComparison.Ordinal))
                Interlocked.Increment(ref reads);
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }
    }
}
