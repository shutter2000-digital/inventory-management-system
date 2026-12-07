using System.Data;
using Inventory.Application.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Identity;

internal sealed class StaffAccountReader(InventoryDbContext db) : IStaffAccountReader
{
    private static readonly Guid[] RoleIds = InventoryRoleCodes.PredefinedIds.Values.ToArray();
    private static readonly string[] RoleCodes = InventoryRoleCodes.PredefinedIds.Keys.ToArray();

    private IQueryable<InventoryRole> KnownRoles => db.Roles.AsNoTracking()
        .Where(role => RoleIds.Contains(role.Id) && RoleCodes.Contains(role.Name!));

    public async Task<StaffAccountPage> ListAsync(StaffAccountQuery query, CancellationToken ct)
    {
        var users = db.Users.AsNoTracking();
        if (query.Active is { } active) users = users.Where(user => user.IsActive == active);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + query.Search.Trim().Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            users = users.Where(user => EF.Functions.ILike(user.UserName!, pattern, "\\")
                || EF.Functions.ILike(user.DisplayName, pattern, "\\"));
        }

        var ordered = query.SortByDisplayName
            ? query.Descending ? users.OrderByDescending(user => EF.Functions.Collate(user.DisplayName, "C"))
                : users.OrderBy(user => EF.Functions.Collate(user.DisplayName, "C"))
            : query.Descending ? users.OrderByDescending(user => EF.Functions.Collate(user.UserName!, "C"))
                : users.OrderBy(user => EF.Functions.Collate(user.UserName!, "C"));

        // Count, page and memberships describe the same committed snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await users.CountAsync(ct);
        var rows = await Project(ordered.ThenBy(user => user.Id).Skip(query.Offset).Take(query.Limit)).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new StaffAccountPage(rows.Select(OrderRoles).ToArray(), count);
    }

    public async Task<StaffAccountView?> ReadAsync(Guid id, CancellationToken ct) =>
        await Project(db.Users.AsNoTracking().Where(user => user.Id == id)).SingleOrDefaultAsync(ct) is { } row
            ? OrderRoles(row) : null;

    public async Task<IReadOnlyList<StaffRoleView>> RolesAsync(CancellationToken ct)
    {
        var roles = await KnownRoles.AsSingleQuery().Select(role => new StaffRoleView(role.Name!, role.DisplayName,
            db.RolePermissions.Where(grant => grant.RoleId == role.Id).Select(grant => grant.PermissionKey).ToArray()))
            .ToArrayAsync(ct);
        return roles.OrderBy(role => role.Code, StringComparer.Ordinal)
            .Select(role => role with { Permissions = role.Permissions.Order(StringComparer.Ordinal).ToArray() }).ToArray();
    }

    // Project only the allowlisted administrative fields, never Identity credentials or contact data.
    private IQueryable<StaffAccountView> Project(IQueryable<InventoryUser> users) =>
        users.AsSingleQuery().Select(user => new StaffAccountView(user.Id, user.UserName!, user.DisplayName, user.IsActive,
            (from membership in db.UserRoles
             join role in KnownRoles on membership.RoleId equals role.Id
             where membership.UserId == user.Id
             select role.Name!).ToArray(), user.MustChangePassword, user.AuthorizationVersion, user.CreatedAt, user.UpdatedAt,
            // Only whether a credential exists is projected; the hash itself never leaves the database.
            user.PasswordHash == null,
            // The recovery address leaves the reader only as a masked hint.
            StaffAccountRecovery.EmailHint(user.Email)));

    private static StaffAccountView OrderRoles(StaffAccountView row) =>
        row with { RoleCodes = row.RoleCodes.Order(StringComparer.Ordinal).ToArray() };
}
