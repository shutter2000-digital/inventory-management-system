namespace Inventory.Application.Audit;

/// <summary>An audit row as stored. The JSON columns are raw and must pass through <see cref="AuditRedaction"/> before leaving the server.</summary>
public sealed record AuditEventRecord(Guid Id, DateTimeOffset RecordedAt, string Action, string TargetType, string? TargetId,
    AuditActorView? Actor, string? Reason, Guid? CorrelationId, string? BeforeData, string? AfterData, string? RelatedRefs);

public sealed record AuditActorView(Guid Id, string Username, string DisplayName);

/// <summary>Filters shared by both scopes. <see cref="From"/> is inclusive and <see cref="To"/> exclusive.</summary>
public sealed record AuditQuery(int Offset, int Limit, Guid? ActorId, string? Action, string? TargetType, string? TargetId,
    DateTimeOffset? From, DateTimeOffset? To, bool Ascending);

public sealed record AuditPage(IReadOnlyList<AuditEventRecord> Items, int TotalCount);

/// <summary>
/// Reads one audit scope at a time. Each method reads only its scope's database view, so a caller
/// authorized for one scope cannot reach the other through a shared query.
/// </summary>
public interface IAuditReader
{
    Task<AuditPage> ListBusinessAsync(AuditQuery query, CancellationToken ct);
    Task<AuditPage> ListSecurityAsync(AuditQuery query, CancellationToken ct);
}
