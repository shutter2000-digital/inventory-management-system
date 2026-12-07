using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Identity;

namespace Inventory.Api.Users;

internal sealed record UserDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Username,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired] bool IsActive,
    [property: JsonRequired] IReadOnlyList<string> RoleCodes,
    [property: JsonRequired] bool MustChangePassword,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired] DateTimeOffset UpdatedAt,
    [property: JsonRequired] bool EnrollmentPending,
    [property: JsonRequired] string? RecoveryEmailHint)
{
    internal static UserDto From(StaffAccountView row) => new(row.Id, row.Username, row.DisplayName,
        row.IsActive, row.RoleCodes, row.MustChangePassword, new RevisionString(row.Version), row.CreatedAt, row.UpdatedAt,
        row.EnrollmentPending, row.RecoveryEmailHint);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UserCreateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 3)] string Username,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string DisplayName,
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason,
    [property: StringLength(254, MinimumLength = 3), EmailAddress] string? Email = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UserEmailRequest(
    [property: JsonRequired, StringLength(254, MinimumLength = 3), EmailAddress] string? Email,
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason,
    [property: JsonRequired] RevisionString ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PasswordResetRequest(
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason);

internal sealed record PasswordResetResponse(
    [property: JsonRequired] string Purpose,
    [property: JsonRequired] DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UserStatusRequest(
    [property: JsonRequired] bool IsActive,
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason,
    [property: JsonRequired] RevisionString ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UserRolesRequest(
    [property: JsonRequired, MaxLength(5)] IReadOnlyList<string> RoleCodes,
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason,
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: StringLength(128, MinimumLength = 1)] string? AuthorizationReference = null);

internal sealed record RoleDto(
    [property: JsonRequired] string Code,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired] IReadOnlyList<string> Permissions)
{
    internal static RoleDto From(StaffRoleView row) => new(row.Code, row.DisplayName, row.Permissions);
}
