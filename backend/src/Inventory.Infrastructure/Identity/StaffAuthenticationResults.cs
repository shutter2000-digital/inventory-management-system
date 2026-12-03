using System.Text.Json.Serialization;

namespace Inventory.Infrastructure.Identity;

public sealed record StaffSession(
    Guid UserId, string Username, string DisplayName, string[] Roles, bool MustChangePassword);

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

public enum StaffSessionRevocationReason
{
    AccountInactive,
    AuthorizationChanged,
    PasswordChanged,
    AccountRecovered
}
