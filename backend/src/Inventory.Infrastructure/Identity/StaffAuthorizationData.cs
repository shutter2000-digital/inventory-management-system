using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Identity;

internal static class StaffAuthorizationData
{
    private static readonly Guid[] PredefinedRoleIds = InventoryRoleCodes.PredefinedIds.Values.ToArray();
    private static readonly string[] PredefinedRoleCodes = InventoryRoleCodes.PredefinedIds.Keys.ToArray();

    internal static async Task<IQueryable<StaffAccountSnapshot>> ReadAccountsAsync(InventoryDbContext context, CancellationToken ct)
    {
        var roles =
            from assignment in context.UserRoles
            join role in context.Roles on assignment.RoleId equals role.Id
            where PredefinedRoleIds.Contains(role.Id) && PredefinedRoleCodes.Contains(role.Name!)
            select new { assignment.UserId, RoleId = role.Id, role.Name };
        var grants = from role in roles
            join mapping in context.RolePermissions on role.RoleId equals mapping.RoleId
            select new { role.UserId, mapping.PermissionKey };
        // During a populated schema upgrade, established access can be read before the new grant table is installed.
        var hasAppointments = await context.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('identity.stock_control_appointments') IS NOT NULL AS "Value" """).SingleAsync(ct);
        if (hasAppointments)
        {
            grants = grants.Concat(context.StockControlAppointments.Where(appointment => appointment.RevokedAt == null)
                .Select(appointment => new { appointment.UserId, appointment.PermissionKey }));
        }

        // Keep both collections in the same statement as account and session state.
        return context.Users.AsNoTracking().AsSingleQuery().Select(account => new StaffAccountSnapshot
        {
            UserId = account.Id,
            Username = account.UserName!,
            DisplayName = account.DisplayName,
            IsActive = account.IsActive,
            AuthorizationVersion = account.AuthorizationVersion,
            MustChangePassword = account.MustChangePassword,
            Roles = roles.Where(role => role.UserId == account.Id).Select(role => role.Name!).ToArray(),
            Permissions = context.Permissions
                .Where(permission => !account.MustChangePassword &&
                    grants.Any(grant => grant.UserId == account.Id && grant.PermissionKey == permission.Key))
                .Select(permission => permission.Key).ToArray()
        });
    }
}

internal sealed class StaffAccountSnapshot
{
    public Guid UserId { get; init; }
    public required string Username { get; init; }
    public required string DisplayName { get; init; }
    public bool IsActive { get; init; }
    public long AuthorizationVersion { get; init; }
    public bool MustChangePassword { get; init; }
    public required string[] Roles { get; init; }
    public required string[] Permissions { get; init; }

    public StaffSession ToSession() => new(Username, DisplayName,
        new StaffActor(UserId, MustChangePassword,
            [.. Roles.Where(StaffRoles.IsPredefined).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. Permissions.Where(PermissionCatalogue.IsKnown).Order(StringComparer.Ordinal)]));
}
