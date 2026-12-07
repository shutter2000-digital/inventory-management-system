namespace Inventory.Application.Identity;

public sealed record StaffAccountView(Guid Id, string Username, string DisplayName, bool IsActive,
    IReadOnlyList<string> RoleCodes, bool MustChangePassword, long Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool EnrollmentPending, string? RecoveryEmailHint);

public sealed record StaffRoleView(string Code, string DisplayName, IReadOnlyList<string> Permissions);
public sealed record StaffAccountQuery(int Offset, int Limit, string? Search, bool? Active,
    bool SortByDisplayName, bool Descending);
public sealed record StaffAccountPage(IReadOnlyList<StaffAccountView> Items, int TotalCount);

public interface IStaffAccountReader
{
    Task<StaffAccountPage> ListAsync(StaffAccountQuery query, CancellationToken ct);
    Task<StaffAccountView?> ReadAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<StaffRoleView>> RolesAsync(CancellationToken ct);
}
