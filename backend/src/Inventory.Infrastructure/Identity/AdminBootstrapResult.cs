namespace Inventory.Infrastructure.Identity;

public enum AdminBootstrapResult
{
    Provisioned,
    AlreadyProvisioned,
    InvalidConfiguration,
    AdministratorAlreadyExists,
    UsernameExists,
    IdentityRejected
}
