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
