using System.Data;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Transactions;

internal sealed class PostgreSqlOperationRecovery(InventoryDbContext db, StaffAuthorization authorization, BusinessActions actions)
    : IOperationRecovery
{
    public async Task<CommittedOperation?> FindAsync(Guid clientOperationId, CancellationToken ct)
    {
        if (authorization.Actor is not { MustChangePassword: false } actor || clientOperationId == Guid.Empty)
        {
            return null;
        }

        // Read committed state before taking the account lock so an in-flight claim looks absent.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var receipt = await db.OperationReceipts.AsNoTracking()
            .Where(row => row.ActorId == actor.UserId && row.ClientOperationId == clientOperationId && row.CommittedAt != null)
            .Select(row => new { row.Action, row.CommittedAt, row.ResultMetadata })
            .SingleOrDefaultAsync(ct);
        if (receipt?.CommittedAt is not { } committedAt || receipt.ResultMetadata is null ||
            actions.Find(receipt.Action) is not { } definition)
        {
            return null;
        }

        var current = await authorization.RevalidateForMutationAsync(ct);
        if (current?.UserId != actor.UserId || definition.Check(current) != AccessDecision.Allowed)
        {
            return null;
        }

        var references = ReceiptMetadata.ReadReferences(receipt.ResultMetadata, definition.TargetType);
        if (references is null)
        {
            return null;
        }
        if (ReceiptMetadata.HasJobReference(references)
            && StaffAuthorization.Check(current, [PermissionKeys.JobsRead]) != AccessDecision.Allowed)
        {
            return null;
        }
        return new CommittedOperation(clientOperationId, receipt.Action, committedAt, references);
    }
}

internal static class ReceiptMetadata
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Write<T>(BusinessOutcome<T> outcome, IReadOnlyList<OperationReference> references) =>
        JsonSerializer.Serialize(new { outcome.Status, outcome.Location, outcome.Body, outcome.TargetId, ResultReferences = references }, Json);

    internal static IReadOnlyList<OperationReference>? ReadReferences(string json, string targetType)
    {
        var recovery = JsonSerializer.Deserialize<RecoveryFields>(json, Json);
        if (recovery is null || recovery.TargetId == Guid.Empty)
        {
            return null;
        }

        // IMS-011 receipts contained just TargetId alongside the replay response.
        return recovery.ResultReferences ?? [new OperationReference(targetType, recovery.TargetId)];
    }

    internal static bool ContainsJobReferences(string json, string targetType) =>
        ReadReferences(json, targetType) is { } references && HasJobReference(references);

    internal static bool HasJobReference(IReadOnlyList<OperationReference> references) =>
        references.Any(reference => reference.Type is "job" or "job_requirement" or "reservation" or "reservation_event");

    private sealed record RecoveryFields(Guid TargetId, OperationReference[]? ResultReferences);
}
