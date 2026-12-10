using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Inventory.Application.Authorization;

namespace Inventory.Infrastructure.Identity;

public sealed record StaffSession(string Username, string DisplayName, StaffActor Actor)
{
    public Guid UserId => Actor.UserId;
    public ImmutableArray<string> Roles => Actor.Roles;
    public ImmutableArray<string> Permissions => Actor.Permissions;
    public bool MustChangePassword => Actor.MustChangePassword;
}

public sealed class StaffSignInResult(StaffSession account, string sessionReference, DateTimeOffset absoluteExpiresAt)
{
    public StaffSession Account { get; } = account;

    [JsonIgnore]
    public string SessionReference { get; } = sessionReference;

    public DateTimeOffset AbsoluteExpiresAt { get; } = absoluteExpiresAt;
}

public enum StaffPasswordChangeResult
{
    Success,
    InvalidSession,
    InvalidCredentials,
    RejectedPassword
}

public enum StaffCredentialResult
{
    Success,
    InvalidCredential,
    RejectedPassword
}

public enum StaffSessionRevocationReason
{
    AccountInactive,
    AuthorizationChanged,
    PasswordChanged,
    AccountRecovered
}
