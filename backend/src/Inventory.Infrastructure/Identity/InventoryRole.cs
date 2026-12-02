using Microsoft.AspNetCore.Identity;

namespace Inventory.Infrastructure.Identity;

public sealed class InventoryRole : IdentityRole<Guid>
{
    public string DisplayName { get; set; } = string.Empty;
}
