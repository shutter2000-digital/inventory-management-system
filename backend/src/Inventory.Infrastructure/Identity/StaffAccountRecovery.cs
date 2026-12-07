using System.Data;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Inventory.Infrastructure.Identity;

public enum RecoveryIssueStatus { Sent, Denied, Hidden, Unavailable, Inactive, EmailMissing, DeliveryFailed }

public sealed record RecoveryIssueResult(RecoveryIssueStatus Status, AccessDecision Decision = AccessDecision.Allowed,
    bool Enrollment = false, DateTimeOffset? ExpiresAt = null);

public enum RecoveryEmailStatus { Changed, Denied, Hidden, Stale, Rejected }

public enum RecoveryCompletionStatus { Completed, Unavailable, InvalidToken, RejectedPassword }

public sealed record RecoveryCompletionResult(RecoveryCompletionStatus Status, IReadOnlyList<string>? PasswordErrors = null);

/// <summary>
/// Issues and redeems one-time password setup and reset links (proposed, ADR 028). Issuing never changes the current
/// password, so a request alone cannot lock anyone out; completion sets the password and revokes every session.
/// </summary>
public sealed class StaffAccountRecovery(
    InventoryDbContext context,
    UserManager<InventoryUser> users,
    StaffAuthorization authorization,
    StaffAuthentication authentication,
    IAuthorizationDenialAudit audit,
    IStaffRecoveryMail mail,
    IOptions<StaffRecoveryOptions> options,
    TimeProvider clock,
    StaffPasswordTiming passwordTiming,
    ILogger<StaffAccountRecovery> logger)
{
    internal const int SecretBytes = 32;
    internal const int EncodedSecretLength = 43;
    internal const int MaximumEmailLength = 254;
    private const int MaximumPasswordLength = 1024;
    private readonly StaffRecoveryOptions settings = options.Value;

    public bool IsConfigured => settings.IsConfigured;

    public async Task<RecoveryIssueResult> IssueAsync(Guid targetId, string reason, CancellationToken ct)
    {
        string[] required = [PermissionKeys.UsersPasswordReset];
        var actor = authorization.Actor;
        var decision = StaffAuthorization.Check(actor, required);
        if (decision != AccessDecision.Allowed) return await DeniedAsync(actor, decision, ct);
        if (!settings.IsConfigured) return new(RecoveryIssueStatus.Unavailable);

        var secret = NewSecret();
        var (refused, token, target) = await RecordAsync(actor!, required, targetId, secret, reason, ct);
        if (refused is not null)
        {
            // The recording transaction has rolled back, so a denial audit commits on its own.
            return refused.Status == RecoveryIssueStatus.Denied ? await DeniedAsync(actor, refused.Decision, ct) : refused;
        }

        var link = new Uri(settings.BaseUri!, "recover#token=" + secret);
        try
        {
            await mail.SendAsync(new StaffRecoveryMessage(target!.Email!, target.DisplayName, link,
                token!.Purpose == StaffRecoveryToken.Enrollment, token.ExpiresAt), ct);
            return new(RecoveryIssueStatus.Sent, Enrollment: token.Purpose == StaffRecoveryToken.Enrollment, ExpiresAt: token.ExpiresAt);
        }
        catch (Exception error) when (error is SmtpException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // The secret never left the server, so withdraw the link rather than leave an undelivered one open.
            logger.LogWarning("A recovery email could not be delivered ({ErrorType}).", error.GetType().Name);
            await WithdrawAsync(token!.Id, token.IssuedBy, target!.Id, CancellationToken.None);
            return new(RecoveryIssueStatus.DeliveryFailed);
        }
    }

    private async Task<(RecoveryIssueResult? Refused, StaffRecoveryToken? Token, InventoryUser? Target)> RecordAsync(
        StaffActor actor, string[] required, Guid targetId, string secret, string reason, CancellationToken ct)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var (current, target, failure) = await LockAsync(actor, required, targetId, ct);
        var refused = failure ?? (!target!.IsActive ? new RecoveryIssueResult(RecoveryIssueStatus.Inactive)
            : string.IsNullOrEmpty(target.Email) ? new RecoveryIssueResult(RecoveryIssueStatus.EmailMissing) : null);
        if (refused is not null) return (refused, null, null);

        var now = clock.GetUtcNow();
        var enrollment = target!.PasswordHash is null;
        await RevokeOpenAsync(target.Id, now, ct);
        var token = new StaffRecoveryToken
        {
            Id = Guid.NewGuid(),
            UserId = target.Id,
            Purpose = enrollment ? StaffRecoveryToken.Enrollment : StaffRecoveryToken.Reset,
            TokenHash = Hash(secret),
            IssuedBy = current!.UserId,
            IssuedAt = now,
            ExpiresAt = now + (enrollment ? settings.EnrollmentLifetime : settings.ResetLifetime)
        };
        context.Add(token);
        Audit(current.UserId, enrollment ? "auth.recovery.enrollmentIssued" : "auth.recovery.resetIssued", target.Id, now, reason);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        context.ChangeTracker.Clear();
        return (null, token, target);
    }

    public async Task<(RecoveryEmailStatus Status, AccessDecision Decision)> SetEmailAsync(Guid targetId, string? email,
        long expectedVersion, string reason, CancellationToken ct)
    {
        string[] required = [PermissionKeys.UsersPasswordReset];
        var actor = authorization.Actor;
        var decision = StaffAuthorization.Check(actor, required);
        if (decision != AccessDecision.Allowed)
        {
            await DeniedAsync(actor, decision, ct);
            return (RecoveryEmailStatus.Denied, decision);
        }
        if (email is not null && NormalizeEmail(email) is null) return (RecoveryEmailStatus.Rejected, AccessDecision.Allowed);

        var (status, refusedDecision) = await ChangeEmailAsync(actor!, required, targetId, email, expectedVersion, reason, ct);
        // A denial is audited after the change transaction has rolled back.
        if (status == RecoveryEmailStatus.Denied) await DeniedAsync(actor, refusedDecision, ct);
        return (status, refusedDecision);
    }

    private async Task<(RecoveryEmailStatus Status, AccessDecision Decision)> ChangeEmailAsync(StaffActor actor, string[] required,
        Guid targetId, string? email, long expectedVersion, string reason, CancellationToken ct)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var (current, target, failure) = await LockAsync(actor, required, targetId, ct);
        if (failure is { } refused)
            return (refused.Status == RecoveryIssueStatus.Denied ? RecoveryEmailStatus.Denied : RecoveryEmailStatus.Hidden, refused.Decision);
        if (target!.AuthorizationVersion != expectedVersion) return (RecoveryEmailStatus.Stale, AccessDecision.Allowed);

        var now = clock.GetUtcNow();
        var address = email is null ? null : NormalizeEmail(email);
        // A changed address is security relevant: bump the version (signing the account out) and withdraw any open link.
        await context.Users.Where(user => user.Id == target.Id).ExecuteUpdateAsync(update => update
            .SetProperty(user => user.Email, address)
            .SetProperty(user => user.NormalizedEmail, address == null ? null : users.NormalizeEmail(address))
            .SetProperty(user => user.EmailConfirmed, false)
            .SetProperty(user => user.AuthorizationVersion, checked(target.AuthorizationVersion + 1))
            .SetProperty(user => user.ConcurrencyStamp, Guid.NewGuid().ToString("N"))
            .SetProperty(user => user.UpdatedAt, now), ct);
        await RevokeOpenAsync(target.Id, now, ct);
        await authentication.RevokeAccountSessionsAsync(target.Id, StaffSessionRevocationReason.AuthorizationChanged, ct);
        Audit(current!.UserId, address is null ? "authorization.account.emailRemoved" : "authorization.account.emailChanged",
            target.Id, now, reason);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (RecoveryEmailStatus.Changed, AccessDecision.Allowed);
    }

    public async Task<RecoveryCompletionResult> CompleteAsync(string secret, string newPassword, CancellationToken ct)
    {
        if (!settings.IsConfigured) return new(RecoveryCompletionStatus.Unavailable);
        if (secret.Length != EncodedSecretLength || !secret.All(IsBase64UrlCharacter) || newPassword.Length is 0 or > MaximumPasswordLength)
        {
            passwordTiming.VerifyUnusedPassword(newPassword);
            return new(RecoveryCompletionStatus.InvalidToken);
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var hash = Hash(secret);
        var token = await context.Set<StaffRecoveryToken>().FromSqlInterpolated($"""
            SELECT * FROM identity.recovery_tokens WHERE token_hash = {hash} FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        var account = token is null ? null : await context.Users.FromSqlInterpolated($"""
            SELECT * FROM identity.users WHERE id = {token.UserId} FOR NO KEY UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        if (token is null || token.ConsumedAt is not null || token.RevokedAt is not null || token.ExpiresAt <= now
            || account is null || !account.IsActive)
        {
            passwordTiming.VerifyUnusedPassword(newPassword);
            Audit(null, "auth.recovery.failed", token?.UserId, now);
            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(RecoveryCompletionStatus.InvalidToken);
        }

        context.Attach(account);
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, account, newPassword);
            errors.AddRange(result.Errors.Select(error => error.Code));
        }
        if (errors.Count != 0)
        {
            // The link stays open so the person can try a stronger password.
            context.ChangeTracker.Clear();
            return new(RecoveryCompletionStatus.RejectedPassword, errors);
        }

        account.PasswordHash = users.PasswordHasher.HashPassword(account, newPassword);
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        account.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        account.MustChangePassword = false;
        account.EmailConfirmed = true;
        account.AccessFailedCount = 0;
        account.LockoutEnd = null;
        account.AuthorizationVersion = checked(account.AuthorizationVersion + 1);
        account.UpdatedAt = now;
        await context.Set<StaffRecoveryToken>().Where(row => row.Id == token.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConsumedAt, now), ct);
        await context.SaveChangesAsync(ct);
        await authentication.RevokeAccountSessionsAsync(account.Id, StaffSessionRevocationReason.AccountRecovered, ct);
        Audit(account.Id, token.Purpose == StaffRecoveryToken.Enrollment ? "auth.recovery.enrollmentCompleted" : "auth.recovery.resetCompleted",
            account.Id, now);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        context.ChangeTracker.Clear();
        return new(RecoveryCompletionStatus.Completed);
    }

    /// <summary>Returns a lower-case canonical address, or null if it is not a single plain address.</summary>
    public static string? NormalizeEmail(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length is > 0 and <= MaximumEmailLength && !trimmed.Any(char.IsControl)
            && MailAddress.TryCreate(trimmed, out var address) && address.Address == trimmed && address.DisplayName.Length == 0
            && address.Host.Contains('.', StringComparison.Ordinal) ? trimmed.ToLowerInvariant() : null;
    }

    /// <summary>Shows an administrator enough to recognize the address without revealing it, e.g. s•••@example.com.</summary>
    public static string? EmailHint(string? email)
    {
        var at = email?.IndexOf('@', StringComparison.Ordinal) ?? -1;
        return at > 0 ? email![0] + "•••" + email[at..] : null;
    }

    private async Task<(StaffActor? Actor, InventoryUser? Target, RecoveryIssueResult? Failure)> LockAsync(
        StaffActor actor, string[] required, Guid targetId, CancellationToken ct)
    {
        await SecurityCoordination.LockAsync(context, ct);
        var accounts = await context.Users.FromSqlInterpolated($"""
            SELECT * FROM identity.users WHERE id = {actor.UserId} OR id = {targetId} ORDER BY id FOR NO KEY UPDATE
            """).AsNoTracking().ToListAsync(ct);
        var current = await authorization.RevalidateForMutationAsync(ct);
        var decision = StaffAuthorization.Check(current, required);
        if (decision != AccessDecision.Allowed || current!.UserId != actor.UserId)
            return (null, null, new(RecoveryIssueStatus.Denied, decision == AccessDecision.Allowed ? AccessDecision.Forbidden : decision));
        var target = accounts.SingleOrDefault(account => account.Id == targetId);
        if (target is null) return (null, null, new(RecoveryIssueStatus.Hidden, AccessDecision.ResourceHidden));
        // Staff change their own password while signed in; an administrator cannot redirect their own recovery.
        if (target.Id == current.UserId) return (null, null, new(RecoveryIssueStatus.Denied, AccessDecision.SelfPrivilegeChange));
        return (current, target, null);
    }

    private Task RevokeOpenAsync(Guid userId, DateTimeOffset now, CancellationToken ct) =>
        context.Set<StaffRecoveryToken>().Where(row => row.UserId == userId && row.ConsumedAt == null && row.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAt, now), ct);

    private async Task WithdrawAsync(Guid tokenId, Guid actorId, Guid targetId, CancellationToken ct)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var now = clock.GetUtcNow();
        await context.Set<StaffRecoveryToken>().Where(row => row.Id == tokenId && row.ConsumedAt == null && row.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAt, now), ct);
        Audit(actorId, "auth.recovery.deliveryFailed", targetId, now);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<RecoveryIssueResult> DeniedAsync(StaffActor? actor, AccessDecision decision, CancellationToken ct)
    {
        context.ChangeTracker.Clear();
        if (actor is not null) await audit.RecordAsync(actor.UserId, decision, PermissionKeys.UsersPasswordReset, ct);
        return new(RecoveryIssueStatus.Denied, decision);
    }

    private void Audit(Guid? actorId, string action, Guid? targetId, DateTimeOffset now, string? reason = null) =>
        context.AuditEvents.Add(new AuditEvent
        {
            ActorId = actorId,
            Action = action,
            TargetType = "staff_account",
            TargetId = targetId?.ToString(),
            RecordedAt = now,
            Reason = reason,
            CorrelationId = AuthorizationDenialAudit.CurrentCorrelationId()
        });

    private static string NewSecret()
    {
        Span<byte> bytes = stackalloc byte[SecretBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));

    private static bool IsBase64UrlCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character is '-' or '_';
}
