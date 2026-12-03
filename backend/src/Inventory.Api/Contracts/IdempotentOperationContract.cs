namespace Inventory.Api.Contracts;

// Attach only to endpoints that enforce the operation receipt protocol.
public sealed class IdempotentOperationContract
{
    public const string KeyHeader = "Idempotency-Key";
    public const string ReplayHeader = "Idempotency-Replayed";
}
