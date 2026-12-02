namespace Inventory.Infrastructure.Identity;

public sealed class AccountSignInEligibility
{
    // Apply this to the current persisted account alongside Identity credential and lockout checks.
    public bool CanSignIn(InventoryUser user) => user.IsActive;
}
