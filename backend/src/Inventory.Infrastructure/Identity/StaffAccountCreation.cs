using System.Data;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Identity;

public sealed record StaffAccountCreate(string Username, string DisplayName, string Reason, string? Email = null);

public enum StaffAccountCreateStatus
{
    Created,
    Denied,
    UsernameTaken,
    Rejected
}

public sealed record StaffAccountCreateResult(StaffAccountCreateStatus Status, AccessDecision Decision, Guid? AccountId = null);

/// <summary>
/// Creates a named account without a credential, roles or active status. Until the company approves an enrollment
/// link is sent (ADR 028), the account cannot sign in; role and status changes use <see cref="AccountSecurityChanges"/>.
/// </summary>
public sealed class StaffAccountCreation(
    InventoryDbContext context,
    UserManager<InventoryUser> users,
    StaffAuthorization authorization,
    IAuthorizationDenialAudit audit,
    TimeProvider clock)
{
    public async Task<StaffAccountCreateResult> CreateAsync(StaffAccountCreate request, CancellationToken cancellationToken)
    {
        string[] required = [PermissionKeys.UsersCreate];
        var actor = authorization.Actor;
        var decision = StaffAuthorization.Check(actor, required);
        if (decision != AccessDecision.Allowed)
        {
            return await DeniedAsync(actor, decision, cancellationToken);
        }

        var committed = false;
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await SecurityCoordination.LockAsync(context, cancellationToken);
            var current = await authorization.RevalidateForMutationAsync(cancellationToken);
            decision = StaffAuthorization.Check(current, required);
            if (decision != AccessDecision.Allowed || current!.UserId != actor!.UserId)
            {
                await transaction.RollbackAsync(cancellationToken);
                return await DeniedAsync(actor, decision == AccessDecision.Allowed ? AccessDecision.Forbidden : decision, cancellationToken);
            }

            var normalized = users.NormalizeName(request.Username);
            if (await context.Users.AnyAsync(user => user.NormalizedUserName == normalized, cancellationToken))
            {
                return new StaffAccountCreateResult(StaffAccountCreateStatus.UsernameTaken, AccessDecision.Allowed);
            }

            var now = clock.GetUtcNow();
            var account = new InventoryUser
            {
                Id = Guid.NewGuid(),
                UserName = request.Username,
                DisplayName = request.DisplayName,
                IsActive = false,
                MustChangePassword = true,
                Email = request.Email,
                NormalizedEmail = request.Email is null ? null : users.NormalizeEmail(request.Email)
            };
            var created = await users.CreateAsync(account);
            if (!created.Succeeded)
            {
                return new StaffAccountCreateResult(
                    created.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
                        ? StaffAccountCreateStatus.UsernameTaken : StaffAccountCreateStatus.Rejected,
                    AccessDecision.Allowed);
            }

            context.AuditEvents.Add(new AuditEvent
            {
                ActorId = current.UserId,
                Action = "authorization.account.created",
                TargetType = "staff_account",
                TargetId = account.Id.ToString(),
                RecordedAt = now,
                Reason = request.Reason,
                CorrelationId = AuthorizationDenialAudit.CurrentCorrelationId(),
                AfterData = JsonSerializer.Serialize(new { isActive = false, roleCodes = Array.Empty<string>() })
            });
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            committed = true;
            return new StaffAccountCreateResult(StaffAccountCreateStatus.Created, AccessDecision.Allowed, account.Id);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: IdentityModelConfiguration.NormalizedUsernameIndex
               })
        {
            return new StaffAccountCreateResult(StaffAccountCreateStatus.UsernameTaken, AccessDecision.Allowed);
        }
        finally
        {
            if (!committed)
            {
                context.ChangeTracker.Clear();
            }
        }
    }

    private async Task<StaffAccountCreateResult> DeniedAsync(StaffActor? actor, AccessDecision decision, CancellationToken ct)
    {
        if (actor is not null)
        {
            await audit.RecordAsync(actor.UserId, decision, PermissionKeys.UsersCreate, ct);
        }
        return new StaffAccountCreateResult(StaffAccountCreateStatus.Denied, decision);
    }
}
