using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Transactions;

internal sealed class PostgreSqlBusinessOperations(InventoryDbContext db, StaffAuthorization authorization, TimeProvider clock)
    : IBusinessOperations
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly BusinessFailure KeyConflict =
        new(409, "operation.keyConflict", "This operation key was already used for a different request.");
    private const int MaximumAttempts = 3;

    public async Task<BusinessResult<T>> ExecuteAsync<T>(BusinessOperation operation, object normalizedPayload,
        Func<StaffActor, DateTimeOffset, CancellationToken, Task<BusinessResult<T>>> apply, CancellationToken ct)
    {
        var actor = authorization.Actor;
        var permission = CheckAccess(actor, operation);
        if (permission != AccessDecision.Allowed)
        {
            return BusinessResult<T>.Reject(BusinessFailure.Denied(permission));
        }
        if (operation.Key == Guid.Empty)
        {
            return BusinessResult<T>.Reject(new BusinessFailure(400, "operation.invalidKey", "Supply a valid operation UUID."));
        }

        var fingerprint = OperationFingerprint.Compute(operation.Action, operation.TargetId, normalizedPayload);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SaveAsync(operation, actor!.UserId, fingerprint, apply, ct);
            }
            catch (Exception error) when (PostgresError(error) is { } databaseError)
            {
                // SaveAsync has disposed and rolled back the entire attempt before control returns here.
                db.ChangeTracker.Clear();
                if (databaseError.SqlState == PostgresErrorCodes.UniqueViolation &&
                    DuplicateField(databaseError.ConstraintName) is { } field)
                {
                    return BusinessResult<T>.Reject(new BusinessFailure(409, "catalogue.duplicateCode",
                        "A catalogue record already uses this normalized value.", field));
                }
                if (databaseError.SqlState is not (PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure))
                {
                    throw;
                }
                if (attempt >= MaximumAttempts)
                {
                    return BusinessResult<T>.Reject(BusinessFailure.Unavailable);
                }
                await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), ct);
            }
        }
    }

    private async Task<BusinessResult<T>> SaveAsync<T>(BusinessOperation operation, Guid actorId, string fingerprint,
        Func<StaffActor, DateTimeOffset, CancellationToken, Task<BusinessResult<T>>> apply, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Revalidation shares the account lock used by status and grant changes.
        // Lock the account before the receipt's actor foreign key and any business rows.
        var actor = await authorization.RevalidateForMutationAsync(ct);
        if (actor?.UserId != actorId)
        {
            return BusinessResult<T>.Reject(BusinessFailure.Denied(AccessDecision.Unauthenticated));
        }
        var permission = CheckAccess(actor, operation);
        if (permission != AccessDecision.Allowed)
        {
            return BusinessResult<T>.Reject(BusinessFailure.Denied(permission));
        }

        var claim = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO control.operation_receipts
                (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES ({claim}, {actorId}, {operation.Key}, {operation.Action}, {fingerprint}, {OperationFingerprint.Version}, {now})
            ON CONFLICT (actor_id, client_operation_id) DO NOTHING
            """, ct);

        if (inserted == 0)
        {
            var receipt = await db.OperationReceipts.AsNoTracking().SingleAsync(row =>
                row.ActorId == actorId && row.ClientOperationId == operation.Key, ct);
            if (receipt.Action != operation.Action || receipt.HashVersion != OperationFingerprint.Version ||
                receipt.PayloadHash != fingerprint)
            {
                return BusinessResult<T>.Reject(KeyConflict);
            }

            var committed = receipt.ResultMetadata is { } stored && receipt.CommittedAt.HasValue
                ? JsonSerializer.Deserialize<BusinessOutcome<T>>(stored, Json)
                : null;
            return committed is null
                ? BusinessResult<T>.Reject(BusinessFailure.Unavailable)
                : new BusinessResult<T>(committed, null, null, Replayed: true);
        }

        var result = await apply(actor, now, ct);
        if (result.Failure is not null)
        {
            return result;
        }
        if (result.Outcome is not { } outcome || result.Audit is not { } audit || audit.TargetId != outcome.TargetId)
        {
            throw new InvalidOperationException("A business command must declare its outcome and audit evidence.");
        }

        db.AuditEvents.Add(new AuditEvent
        {
            ActorId = actor.UserId,
            OperationReceiptId = claim,
            Scope = "business",
            Action = operation.Action,
            TargetType = audit.TargetType,
            TargetId = audit.TargetId.ToString(),
            RecordedAt = now,
            Reason = audit.Reason,
            CorrelationId = Guid.TryParseExact(Activity.Current?.TraceId.ToHexString(), "N", out var trace) ? trace : null,
            BeforeData = audit.Before is null ? null : JsonSerializer.Serialize(audit.Before, Json),
            AfterData = JsonSerializer.Serialize(audit.After, Json),
            RelatedRefs = JsonSerializer.Serialize(new[] { new { type = audit.TargetType, id = audit.TargetId } }, Json)
        });
        await db.SaveChangesAsync(ct);
        var metadata = JsonSerializer.Serialize(outcome, Json);
        var observed = clock.GetUtcNow();
        var completedAt = observed < now ? now : observed;
        var completed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE control.operation_receipts
            SET result_metadata = CAST({metadata} AS jsonb), committed_at = {completedAt}
            WHERE id = {claim} AND committed_at IS NULL
            """, ct);
        if (completed != 1)
        {
            throw new InvalidOperationException("Could not complete the operation receipt.");
        }
        await transaction.CommitAsync(ct);
        return result;
    }

    private static AccessDecision CheckAccess(StaffActor? actor, BusinessOperation operation)
    {
        var decision = StaffAuthorization.Check(actor, [operation.Permission]);
        return decision == AccessDecision.Allowed && operation.RequiresStandardMaterialScope &&
            InventoryReadVisibility.Materials(actor) != InventoryReadScope.Standard
            ? AccessDecision.Forbidden : decision;
    }

    private static PostgresException? PostgresError(Exception error) =>
        error as PostgresException ?? (error as DbUpdateException)?.InnerException as PostgresException;

    private static string? DuplicateField(string? constraint) => constraint switch
    {
        "ux_materials_code_key" or "ux_material_categories_code_key" or "ux_units_of_measure_code_key" => "code",
        "ux_material_categories_name_key" => "name",
        "ux_units_of_measure_symbol_key" => "symbol",
        _ => null
    };
}
