namespace Inventory.Infrastructure.Identity;

public sealed class AdminBootstrapRecord
{
    internal const short SingletonId = 1;

    private AdminBootstrapRecord()
    {
    }

    internal AdminBootstrapRecord(Guid userId, DateTimeOffset provisionedAt)
    {
        UserId = userId;
        ProvisionedAt = provisionedAt;
    }

    public short Id { get; private set; } = SingletonId;
    public Guid UserId { get; private set; }
    public DateTimeOffset ProvisionedAt { get; private set; }
}
