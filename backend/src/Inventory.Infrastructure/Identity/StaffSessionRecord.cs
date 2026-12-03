namespace Inventory.Infrastructure.Identity;

internal sealed class StaffSessionRecord
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public InventoryUser User { get; private set; } = null!;
    public string TicketKeyHash { get; init; } = string.Empty;
    public long AuthorizationVersion { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset LastSeenAt { get; init; }
    public DateTimeOffset IdleExpiresAt { get; init; }
    public DateTimeOffset AbsoluteExpiresAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
    public string? RevokedReason { get; init; }
}

internal sealed class AuthenticationAuditEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ActorId { get; init; }
    public string Scope { get; init; } = "security";
    public string Action { get; init; } = string.Empty;
    public string TargetType { get; init; } = string.Empty;
    public string? TargetId { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public string? Reason { get; init; }
    public Guid? CorrelationId { get; init; }
    public string? BeforeData { get; init; }
    public string? AfterData { get; init; }
    public string? RelatedRefs { get; init; }
}
