using System.Data;
using System.Security.Cryptography;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inventory.Infrastructure.Identity;

public sealed class StaffAuthentication(
    InventoryDbContext context,
    UserManager<InventoryUser> users,
    IOptions<StaffAuthenticationOptions> options,
    TimeProvider clock,
    AccountSignInEligibility eligibility,
    StaffPasswordTiming passwordTiming)
{
    private const int ReferenceBytes = 32;
    private const int EncodedReferenceLength = 44;
    private const int MaxPasswordLength = 1024;
    private readonly StaffAuthenticationOptions settings = options.Value;

    public async Task<StaffSignInResult?> StartSessionAsync(
        string username, string password, string? previousSessionReference, CancellationToken ct)
    {
        var normalized = users.NormalizeName(username.Trim());
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Length > IdentityModelConfiguration.UsernameMaxLength
            || password.Length is 0 or > MaxPasswordLength)
        {
            return null;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var previousHash = HashReference(previousSessionReference);
        var previousUserId = previousHash is null ? null : await FindSessionUserIdAsync(previousHash, ct);

        // Account switches may rotate another account's cookie. Lock both account rows in UUID order.
        var accounts = await context.Users.FromSqlInterpolated($"""
            SELECT * FROM identity.users
            WHERE normalized_user_name = {normalized} OR id = {previousUserId}
            ORDER BY id FOR NO KEY UPDATE
            """).AsNoTracking().ToListAsync(ct);
        var account = accounts.SingleOrDefault(user => user.NormalizedUserName == normalized);
        var now = clock.GetUtcNow();
        if (account is null || !eligibility.CanSignIn(account) || IsLocked(account, now) || account.PasswordHash is null)
        {
            passwordTiming.VerifyUnusedPassword(password);
            RecordAccountEvent("auth.signIn.failed", account?.Id, now);
            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        // Identity's credential updates look up the normalized username during validation.
        // Attach the locked instance first so that lookup resolves the same entity.
        context.Attach(account);
        if (!await users.CheckPasswordAsync(account, password))
        {
            if (account.LockoutEnabled)
            {
                RequireIdentitySuccess(await users.AccessFailedAsync(account));
                if (account.AccessFailedCount == 0)
                {
                    // Identity resets the count at its threshold. Use the same clock as our lockout check.
                    RequireIdentitySuccess(await users.SetLockoutEndDateAsync(account, now + settings.LockoutDuration));
                    RecordAccountEvent("auth.lockout", account.Id, now);
                }
            }

            RecordAccountEvent("auth.signIn.failed", account.Id, now);
            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        if (account.AccessFailedCount != 0)
        {
            RequireIdentitySuccess(await users.ResetAccessFailedCountAsync(account));
        }

        now = clock.GetUtcNow();
        if (previousHash is not null && previousUserId is Guid previousAccount
            && accounts.Any(user => user.Id == previousAccount))
        {
            var previous = await ReadStoredSessionAsync(previousHash, ct);
            if (previous is { RevokedAt: null } && previous.UserId == previousAccount
                && await RevokeAsync(context.StaffSessions.Where(candidate => candidate.Id == previous.Id),
                    "replaced", now, ct) != 0)
            {
                RecordSessionEvent("auth.session.revoked", previous, now, "replaced");
            }
        }

        var secret = RandomNumberGenerator.GetBytes(ReferenceBytes);
        var expiresAt = now + settings.AbsoluteLifetime;
        var session = new StaffSessionRecord
        {
            Id = Guid.NewGuid(),
            UserId = account.Id,
            TicketKeyHash = HashSecret(secret),
            AuthorizationVersion = account.AuthorizationVersion,
            CreatedAt = now,
            LastSeenAt = now,
            IdleExpiresAt = Earlier(now + settings.IdleTimeout, expiresAt),
            AbsoluteExpiresAt = expiresAt
        };
        var accountSnapshots = await StaffAuthorizationData.ReadAccountsAsync(context, ct);
        var current = await accountSnapshots.SingleAsync(user => user.UserId == account.Id, ct);
        context.StaffSessions.Add(session);
        RecordSessionEvent("auth.signIn.succeeded", session, now);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new StaffSignInResult(current.ToSession(), Convert.ToBase64String(secret), expiresAt);
    }

    public async Task<StaffSession?> ValidateSessionAsync(string? sessionReference, CancellationToken ct)
    {
        var hash = HashReference(sessionReference);
        if (hash is null)
        {
            return null;
        }

        var snapshot = await ReadSnapshotAsync(hash, ct);
        var now = clock.GetUtcNow();
        if (snapshot is null || !IsUnexpired(snapshot.Stored, now))
        {
            return null;
        }

        if (snapshot.IsCurrent && !NeedsRefresh(snapshot.Stored, now))
        {
            return snapshot.Account.ToSession();
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var account = await LockAccountAsync(snapshot.Stored.UserId, ct);
        if (account is null)
        {
            return null;
        }

        snapshot = await ReadSnapshotAsync(hash, ct);
        now = clock.GetUtcNow();
        if (snapshot is null || !IsUnexpired(snapshot.Stored, now))
        {
            return null;
        }

        if (!snapshot.IsCurrent)
        {
            var reason = snapshot.Account.IsActive ? "authorization_changed" : "account_inactive";
            var affected = await RevokeAsync(context.StaffSessions.Where(session =>
                session.UserId == account.Id && (!snapshot.Account.IsActive || session.AuthorizationVersion != account.AuthorizationVersion)),
                reason, now, ct);
            if (affected != 0)
            {
                RecordAccountEvent("auth.session.revoked", account.Id, now, reason);
                await context.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return null;
        }

        var stored = snapshot.Stored;
        if (NeedsRefresh(stored, now))
        {
            var idleExpiry = Earlier(now + settings.IdleTimeout, stored.AbsoluteExpiresAt);
            var updated = await context.StaffSessions.Where(session => session.Id == stored.Id
                    && session.RevokedAt == null && session.LastSeenAt == stored.LastSeenAt
                    && session.IdleExpiresAt > now && session.AbsoluteExpiresAt > now)
                .ExecuteUpdateAsync(change => change
                    .SetProperty(session => session.LastSeenAt, now)
                    .SetProperty(session => session.IdleExpiresAt, idleExpiry), ct);
            if (updated != 1)
            {
                return null;
            }
        }

        await transaction.CommitAsync(ct);
        return snapshot.Account.ToSession();
    }

    public async Task<StaffActor?> RevalidateForMutationAsync(string reference, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Revalidation requires the current mutation transaction.");
        }

        var hash = HashReference(reference);
        if (hash is null || await LockSessionAccountAsync(hash, ct) is null)
        {
            return null;
        }

        // Session writers lock the same account before changing the session.
        var snapshot = await ReadSnapshotAsync(hash, ct);
        return snapshot is { IsCurrent: true } && IsUnexpired(snapshot.Stored, clock.GetUtcNow())
            ? snapshot.Account.ToSession().Actor
            : null;
    }

    public async Task<bool> LogoutAsync(string sessionReference, CancellationToken ct)
    {
        var hash = HashReference(sessionReference);
        if (hash is null)
        {
            return false;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var account = await LockSessionAccountAsync(hash, ct);
        var session = await ReadStoredSessionAsync(hash, ct);
        var now = clock.GetUtcNow();
        if (!IsCurrent(account, session, now))
        {
            return false;
        }

        var revoked = await RevokeAsync(context.StaffSessions.Where(item => item.Id == session!.Id), "signed_out", now, ct);
        if (revoked != 1)
        {
            return false;
        }

        RecordSessionEvent("auth.logout", session!, now);
        RecordSessionEvent("auth.session.revoked", session!, now, "signed_out");
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<StaffPasswordChangeResult> ChangePasswordAsync(
        string sessionReference, string currentPassword, string newPassword, CancellationToken ct)
    {
        var hash = HashReference(sessionReference);
        if (hash is null)
        {
            return StaffPasswordChangeResult.InvalidSession;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var account = await LockSessionAccountAsync(hash, ct);
        var session = await ReadStoredSessionAsync(hash, ct);
        if (account is null || !IsCurrent(account, session, clock.GetUtcNow()))
        {
            return StaffPasswordChangeResult.InvalidSession;
        }

        if (currentPassword.Length is 0 or > MaxPasswordLength)
        {
            return StaffPasswordChangeResult.InvalidCredentials;
        }

        if (newPassword.Length is 0 or > MaxPasswordLength || newPassword == currentPassword)
        {
            return StaffPasswordChangeResult.RejectedPassword;
        }

        context.Attach(account);
        var result = await users.ChangePasswordAsync(account, currentPassword, newPassword);
        if (!result.Succeeded)
        {
            return result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.PasswordMismatch))
                ? StaffPasswordChangeResult.InvalidCredentials
                : StaffPasswordChangeResult.RejectedPassword;
        }

        account.MustChangePassword = false;
        account.AuthorizationVersion = checked(account.AuthorizationVersion + 1);
        var now = clock.GetUtcNow();
        await RevokeAccountRecordsAsync(account.Id, "password_changed", now, ct);
        RecordAccountEvent("auth.password.changed", account.Id, now);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return StaffPasswordChangeResult.Success;
    }

    // Local demonstration only. A real delivery workflow must verify the recipient separately.
    public async Task<(AccessDecision Decision, string? Token)> IssueDemoCredentialAsync(
        Guid targetId, StaffAuthorization authorization, CancellationToken ct)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await SecurityCoordination.LockAsync(context, ct);
        var actor = await authorization.RevalidateForMutationAsync(ct);
        var access = StaffAuthorization.Check(actor, [PermissionKeys.UsersRead, PermissionKeys.UsersPasswordReset]);
        if (access != AccessDecision.Allowed) return (access, null);
        if (actor!.UserId == targetId) return (AccessDecision.SelfPrivilegeChange, null);
        if (!await context.Users.AnyAsync(user => user.Id == actor.UserId && user.NormalizedUserName!.StartsWith("DEMO-"), ct))
        {
            return (AccessDecision.Forbidden, null);
        }

        var target = await LockAccountAsync(targetId, ct);
        if (!EligibleForDemoCredential(target) || await HasDemoOperatorRoleAsync(target.Id, ct))
            return (AccessDecision.ResourceHidden, null);
        var token = await users.GeneratePasswordResetTokenAsync(target);
        context.AuditEvents.Add(new AuditEvent
        {
            ActorId = actor.UserId, Action = "auth.demoCredential.issued", TargetType = "staff_account",
            TargetId = targetId.ToString(), RecordedAt = clock.GetUtcNow(), Reason = "Synthetic identity verified for local handoff"
        });
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (AccessDecision.Allowed, token);
    }

    public async Task<StaffCredentialResult> CompleteDemoCredentialAsync(
        Guid userId, string token, string newPassword, CancellationToken ct)
    {
        if (newPassword.Length is 0 or > MaxPasswordLength)
        {
            return StaffCredentialResult.RejectedPassword;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var account = await LockAccountAsync(userId, ct);
        if (!EligibleForDemoCredential(account) || await HasDemoOperatorRoleAsync(account.Id, ct))
        {
            return StaffCredentialResult.InvalidCredential;
        }

        var enrolling = account!.PasswordHash is null;
        context.Attach(account);
        var result = await users.ResetPasswordAsync(account, token, newPassword);
        if (!result.Succeeded)
        {
            return result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken))
                ? StaffCredentialResult.InvalidCredential
                : StaffCredentialResult.RejectedPassword;
        }

        // Keep activation in the reviewed administrator status flow. ResetPassword rotates the security stamp.
        account.MustChangePassword = false;
        account.AccessFailedCount = 0;
        account.LockoutEnd = null;
        account.AuthorizationVersion = checked(account.AuthorizationVersion + 1);
        var now = clock.GetUtcNow();
        await RevokeAccountRecordsAsync(account.Id, "account_recovered", now, ct);
        RecordAccountEvent(enrolling ? "auth.credential.enrolled" : "auth.credential.recovered", account.Id, now);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return StaffCredentialResult.Success;
    }

    private Task<bool> HasDemoOperatorRoleAsync(Guid id, CancellationToken ct) =>
        context.UserRoles.AnyAsync(link => link.UserId == id
            && (link.RoleId == InventoryRoleCodes.SystemAdminId || link.RoleId == InventoryRoleCodes.ManagementApproverId), ct);

    private static bool EligibleForDemoCredential(
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] InventoryUser? account) =>
        account?.UserName?.StartsWith("demo-", StringComparison.OrdinalIgnoreCase) == true
        && (account.PasswordHash is null ? !account.IsActive : account.IsActive);

    // Account administration can compose revocation with its own mutation, holding accounts before sessions.
    public async Task<int> RevokeAccountSessionsAsync(Guid userId, StaffSessionRevocationReason reason, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Session revocation requires an account mutation transaction.");
        }

        var persistedReason = reason switch
        {
            StaffSessionRevocationReason.AccountInactive => "account_inactive",
            StaffSessionRevocationReason.AuthorizationChanged => "authorization_changed",
            StaffSessionRevocationReason.PasswordChanged => "password_changed",
            StaffSessionRevocationReason.AccountRecovered => "account_recovered",
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
        if (await LockAccountAsync(userId, ct) is null)
        {
            return 0;
        }

        var affected = await RevokeAccountRecordsAsync(userId, persistedReason, clock.GetUtcNow(), ct);
        if (affected != 0)
        {
            await context.SaveChangesAsync(ct);
        }

        return affected;
    }

    private Task<Guid?> FindSessionUserIdAsync(string hash, CancellationToken ct) =>
        context.StaffSessions.Where(session => session.TicketKeyHash == hash)
            .Select(session => (Guid?)session.UserId).SingleOrDefaultAsync(ct);

    private async Task<InventoryUser?> LockSessionAccountAsync(string hash, CancellationToken ct) =>
        await FindSessionUserIdAsync(hash, ct) is Guid userId ? await LockAccountAsync(userId, ct) : null;

    private Task<InventoryUser?> LockAccountAsync(Guid userId, CancellationToken ct) =>
        context.Users.FromSqlInterpolated($"""
            SELECT * FROM identity.users WHERE id = {userId} FOR NO KEY UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(ct);

    private Task<StaffSessionRecord?> ReadStoredSessionAsync(string hash, CancellationToken ct) =>
        context.StaffSessions.AsNoTracking().SingleOrDefaultAsync(session => session.TicketKeyHash == hash, ct);

    private async Task<SessionSnapshot?> ReadSnapshotAsync(string hash, CancellationToken ct)
    {
        var accounts = await StaffAuthorizationData.ReadAccountsAsync(context, ct);
        return await (from session in context.StaffSessions.AsNoTracking()
            join account in accounts on session.UserId equals account.UserId
            where session.TicketKeyHash == hash
            select new SessionSnapshot(session, account)).SingleOrDefaultAsync(ct);
    }

    private async Task<int> RevokeAccountRecordsAsync(Guid userId, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var affected = await RevokeAsync(context.StaffSessions.Where(session => session.UserId == userId), reason, now, ct);
        if (affected != 0)
        {
            RecordAccountEvent("auth.session.revoked", userId, now, reason);
        }

        return affected;
    }

    private static Task<int> RevokeAsync(IQueryable<StaffSessionRecord> sessions, string reason, DateTimeOffset now, CancellationToken ct) =>
        sessions.Where(session => session.RevokedAt == null)
            .ExecuteUpdateAsync(change => change
                .SetProperty(session => session.RevokedAt, session => session.CreatedAt > now ? session.CreatedAt : now)
                .SetProperty(session => session.RevokedReason, reason), ct);

    private void RecordAccountEvent(string action, Guid? accountId, DateTimeOffset now, string? reason = null) =>
        context.AuditEvents.Add(new AuditEvent
        {
            ActorId = accountId, Action = action, TargetType = "staff_account", TargetId = accountId?.ToString(),
            RecordedAt = now, Reason = reason
        });

    private void RecordSessionEvent(string action, StaffSessionRecord session, DateTimeOffset now, string? reason = null) =>
        context.AuditEvents.Add(new AuditEvent
        {
            ActorId = session.UserId, Action = action, TargetType = "staff_session", TargetId = session.Id.ToString(),
            RecordedAt = now, Reason = reason
        });

    private static bool IsUnexpired(StaffSessionRecord session, DateTimeOffset now) =>
        session.RevokedAt is null && session.IdleExpiresAt > now && session.AbsoluteExpiresAt > now;

    private static bool IsCurrent(InventoryUser? account, StaffSessionRecord? session, DateTimeOffset now) =>
        account is { IsActive: true } && session is not null && account.Id == session.UserId
        && account.AuthorizationVersion == session.AuthorizationVersion && IsUnexpired(session, now);

    private bool NeedsRefresh(StaffSessionRecord session, DateTimeOffset now) =>
        session.IdleExpiresAt < session.AbsoluteExpiresAt && now - session.LastSeenAt >= settings.LastSeenInterval;

    private static bool IsLocked(InventoryUser account, DateTimeOffset now) =>
        account.LockoutEnabled && account.LockoutEnd > now;

    private static DateTimeOffset Earlier(DateTimeOffset first, DateTimeOffset second) => first < second ? first : second;

    private static void RequireIdentitySuccess(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity account state could not be updated.");
        }
    }

    private static string? HashReference(string? reference)
    {
        if (reference?.Length != EncodedReferenceLength)
        {
            return null;
        }

        Span<byte> secret = stackalloc byte[ReferenceBytes];
        return Convert.TryFromBase64String(reference, secret, out var bytesWritten) && bytesWritten == ReferenceBytes
            ? HashSecret(secret)
            : null;
    }

    private static string HashSecret(ReadOnlySpan<byte> secret) => Convert.ToHexStringLower(SHA256.HashData(secret));

    private sealed record SessionSnapshot(StaffSessionRecord Stored, StaffAccountSnapshot Account)
    {
        public bool IsCurrent => Account.IsActive && Account.AuthorizationVersion == Stored.AuthorizationVersion;
    }
}
