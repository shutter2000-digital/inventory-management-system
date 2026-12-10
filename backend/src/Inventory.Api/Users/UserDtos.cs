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
    [property: JsonRequired] DateTimeOffset UpdatedAt)
{
    internal static UserDto From(StaffAccountView row) => new(row.Id, row.Username, row.DisplayName,
        row.IsActive, row.RoleCodes, row.MustChangePassword, new RevisionString(row.Version), row.CreatedAt, row.UpdatedAt);
}

internal sealed record RoleDto(
    [property: JsonRequired] string Code,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired] IReadOnlyList<string> Permissions)
{
    internal static RoleDto From(StaffRoleView row) => new(row.Code, row.DisplayName, row.Permissions);
}
