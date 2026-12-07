using System.Data;
using Inventory.Application.Audit;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Transactions;

internal sealed class AuditReader(InventoryDbContext db) : IAuditReader
{
    public Task<AuditPage> ListBusinessAsync(AuditQuery query, CancellationToken ct) =>
        ListAsync(db.Set<BusinessAuditRow>().AsNoTracking(), query, ct);

    public Task<AuditPage> ListSecurityAsync(AuditQuery query, CancellationToken ct) =>
        ListAsync(db.Set<SecurityAuditRow>().AsNoTracking(), query, ct);

    private async Task<AuditPage> ListAsync<T>(IQueryable<T> rows, AuditQuery query, CancellationToken ct) where T : AuditViewRow
    {
        if (query.ActorId is { } actor) rows = rows.Where(row => row.ActorId == actor);
        if (query.Action is { } action) rows = rows.Where(row => row.Action == action);
        if (query.TargetType is { } type) rows = rows.Where(row => row.TargetType == type);
        if (query.TargetId is { } target) rows = rows.Where(row => row.TargetId == target);
        if (query.From is { } from) rows = rows.Where(row => row.RecordedAt >= from);
        if (query.To is { } to) rows = rows.Where(row => row.RecordedAt < to);

        // Ties on the recording instant use the event UUID so paging is deterministic.
        var ordered = query.Ascending
            ? rows.OrderBy(row => row.RecordedAt).ThenBy(row => row.Id)
            : rows.OrderByDescending(row => row.RecordedAt).ThenByDescending(row => row.Id);

        // Count and page describe the same committed snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await rows.CountAsync(ct);
        var page = await ordered.Skip(query.Offset).Take(query.Limit)
            .GroupJoin(db.Users.AsNoTracking(), row => row.ActorId, user => (Guid?)user.Id, (row, users) => new { row, users })
            .SelectMany(item => item.users.DefaultIfEmpty(), (item, user) => new
            {
                item.row,
                Actor = user == null ? null : new AuditActorView(user.Id, user.UserName!, user.DisplayName)
            })
            .ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new AuditPage(page.Select(item => new AuditEventRecord(item.row.Id, item.row.RecordedAt, item.row.Action,
            item.row.TargetType, item.row.TargetId, item.Actor, item.row.Reason, item.row.CorrelationId,
            item.row.BeforeData, item.row.AfterData, item.row.RelatedRefs)).ToArray(), count);
    }
}
