using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Transactions;

internal sealed class PostgreSqlBusinessOperations(InventoryDbContext db, StaffAuthorization authorization, BusinessActions actions,
    TimeProvider clock)
    : IBusinessOperations
{
    private static readonly BusinessFailure KeyConflict =
        new(409, "operation.keyConflict", "This operation key was already used for a different request.");
    private static readonly BusinessFailure ResourcesChanged =
        new(409, "operation.resourcesChanged", "The affected records changed. Review the current state and retry.");
    private const int MaximumAttempts = 3;

    public async Task<BusinessResult<T>> ExecuteAsync<T>(BusinessOperation operation, object normalizedPayload,
        Func<BusinessTransaction, CancellationToken, Task<BusinessResult<T>>> apply, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException("A business operation must use the existing transaction scope without a nested commit.");
        }
        var actor = authorization.Actor;
        var definition = actions.Find(operation.Action);
        var permission = definition?.Check(actor) ?? AccessDecision.Forbidden;
        if (permission != AccessDecision.Allowed || definition is null)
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
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = await SaveAsync(operation, definition, actor!.UserId, fingerprint, apply, ct);
                if (result.Failure is not null || result.RecomputeResources)
                {
                    db.ChangeTracker.Clear();
                }
                if (!result.RecomputeResources)
                {
                    return result;
                }
                if (attempt >= MaximumAttempts)
                {
                    return BusinessResult<T>.Reject(ResourcesChanged);
                }
            }
            catch (Exception error) when (PostgresError(error) is { } databaseError)
            {
                // SaveAsync has disposed and rolled back the entire attempt before control returns here.
                db.ChangeTracker.Clear();
                if (databaseError.SqlState == PostgresErrorCodes.UniqueViolation &&
                    DuplicateValue(databaseError.ConstraintName) is { } duplicate)
                {
                    return BusinessResult<T>.Reject(duplicate);
                }
                if (databaseError.SqlState is not (PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure))
                {
                    throw;
                }
                if (attempt >= MaximumAttempts)
                {
                    return BusinessResult<T>.Reject(BusinessFailure.Unavailable);
                }
            }
            catch
            {
                db.ChangeTracker.Clear();
                throw;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), ct);
        }
    }

    private async Task<BusinessResult<T>> SaveAsync<T>(BusinessOperation operation, BusinessAction definition, Guid actorId,
        string fingerprint, Func<BusinessTransaction, CancellationToken, Task<BusinessResult<T>>> apply, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Account writes share bootstrap's lock order: security coordination before any account row.
        if (definition.StaffAccountSecurity) await SecurityCoordination.LockAsync(db, ct);
        // Revalidation shares the account lock used by status and grant changes.
        // Lock the account before the receipt's actor foreign key and any business rows.
        var actor = await authorization.RevalidateForMutationAsync(ct);
        if (actor?.UserId != actorId)
        {
            return BusinessResult<T>.Reject(BusinessFailure.Denied(AccessDecision.Unauthenticated));
        }
        var permission = definition.Check(actor);
        if (permission != AccessDecision.Allowed)
        {
            return BusinessResult<T>.Reject(BusinessFailure.Denied(permission));
        }

        var claim = Guid.NewGuid();
        var now = GetDatabaseTime();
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

            if (receipt.ResultMetadata is { } metadataJson
                && ReceiptMetadata.ContainsJobReferences(metadataJson, definition.TargetType)
                && StaffAuthorization.Check(actor, [PermissionKeys.JobsRead]) != AccessDecision.Allowed)
            {
                return BusinessResult<T>.Reject(BusinessFailure.Denied(AccessDecision.Forbidden));
            }

            var committed = receipt.ResultMetadata is { } stored && receipt.CommittedAt.HasValue
                ? JsonSerializer.Deserialize<BusinessOutcome<T>>(stored, ReceiptMetadata.Json)
                : null;
            return committed is null
                ? BusinessResult<T>.Reject(BusinessFailure.Unavailable)
                : new BusinessResult<T>(committed, null, null, Replayed: true, CommittedAt: receipt.CommittedAt);
        }

        var result = await apply(new BusinessTransaction(claim, actor, now), ct);
        if (result.Failure is not null || result.RecomputeResources)
        {
            return result;
        }
        if (result.Outcome is not { } outcome || result.Audit is not { } audit || audit.TargetId != outcome.TargetId
            || audit.TargetId == Guid.Empty || audit.TargetType != definition.TargetType)
        {
            throw new InvalidOperationException("A business command must declare its outcome and audit evidence.");
        }

        OperationReference[] references = [new(audit.TargetType, audit.TargetId), .. audit.RelatedReferences ?? []];
        db.AuditEvents.Add(new AuditEvent
        {
            ActorId = actor.UserId,
            OperationReceiptId = claim,
            Scope = definition.StaffAccountSecurity ? "security" : "business",
            Action = operation.Action,
            TargetType = audit.TargetType,
            TargetId = audit.TargetId.ToString(),
            RecordedAt = now,
            Reason = audit.Reason,
            CorrelationId = Guid.TryParseExact(Activity.Current?.TraceId.ToHexString(), "N", out var trace) ? trace : null,
            BeforeData = audit.Before is null ? null : JsonSerializer.Serialize(audit.Before, ReceiptMetadata.Json),
            AfterData = JsonSerializer.Serialize(audit.After, ReceiptMetadata.Json),
            RelatedRefs = definition.StaffAccountSecurity
                ? SecurityApprovalReferences(audit)
                : JsonSerializer.Serialize(references, ReceiptMetadata.Json)
        });
        await db.SaveChangesAsync(ct);
        var metadata = ReceiptMetadata.Write(outcome, references);
        var observed = GetDatabaseTime();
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
        return result with { CommittedAt = completedAt };
    }

    private DateTimeOffset GetDatabaseTime()
    {
        // PostgreSQL stores microseconds. The immediate response and durable replay must use the same value.
        var ticks = clock.GetUtcNow().UtcTicks;
        return new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }

    private static PostgresException? PostgresError(Exception error)
    {
        // The provider can wrap a transient database error outside DbUpdateException.
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is PostgresException postgres)
            {
                return postgres;
            }
        }
        return null;
    }

    private static string? SecurityApprovalReferences(BusinessAudit audit) => audit switch
    {
        { ApprovalReference: not null, ApproverUsername: not null } =>
            JsonSerializer.Serialize(new { approvalReference = audit.ApprovalReference, approverUsername = audit.ApproverUsername }),
        { ApprovalReference: not null } => JsonSerializer.Serialize(new { approvalReference = audit.ApprovalReference }),
        _ => null
    };

    private static BusinessFailure? DuplicateValue(string? constraint)
    {
        if (constraint == IdentityModelConfiguration.NormalizedUsernameIndex) return StaffAccountCommands.UsernameTaken;
        if (constraint == "ux_jobs_external_reference_key")
            return new BusinessFailure(409, "job.duplicateReference", "A job already uses this normalized reference.", "jobCardReference");

        var field = constraint switch
        {
            "ux_materials_code_key" or "ux_material_categories_code_key" or "ux_units_of_measure_code_key"
                or "ux_suppliers_reference_key" => "code",
            "ux_material_categories_name_key" => "name",
            "ux_units_of_measure_symbol_key" => "symbol",
            _ => null
        };
        return field is null ? null : new BusinessFailure(409, "catalogue.duplicateCode",
            "A catalogue record already uses this normalized value.", field);
    }
}
