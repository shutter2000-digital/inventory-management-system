using Microsoft.AspNetCore.Identity;

namespace Inventory.Infrastructure.Identity;

public sealed class InventoryUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public long AuthorizationVersion { get; set; } = 1;
    public bool MustChangePassword { get; set; } = true;
    public DateTimeOffset CreatedAt { get; internal set; }
    public DateTimeOffset UpdatedAt { get; internal set; }
}
