using System.Data;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Identity;

public sealed class AdminBootstrap(InventoryDbContext context, UserManager<InventoryUser> users)
{
    public async Task<AdminBootstrapResult> RunAsync(AdminBootstrapOptions options, CancellationToken cancellationToken)
    {
        var username = options.Username?.Trim();
        var displayName = options.DisplayName?.Trim();
        var password = options.Password;

        if (string.IsNullOrWhiteSpace(username) || username.Length > IdentityModelConfiguration.UsernameMaxLength
            || string.IsNullOrWhiteSpace(displayName) || displayName.Length > IdentityModelConfiguration.DisplayNameMaxLength
            || string.IsNullOrWhiteSpace(password))
        {
            return AdminBootstrapResult.InvalidConfiguration;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        // Serialize initial administrator provisioning for this database until commit or rollback.
        await context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(732001, 6)", cancellationToken);

        var normalizedUsername = users.NormalizeName(username);
        var existingUserId = await context.Users
            .Where(user => user.NormalizedUserName == normalizedUsername)
            .Select(user => (Guid?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
        var bootstrapUserId = await context.AdminBootstrapRecords
            .Select(record => (Guid?)record.UserId)
            .SingleOrDefaultAsync(cancellationToken);

        if (bootstrapUserId is not null)
        {
            return bootstrapUserId == existingUserId
                ? AdminBootstrapResult.AlreadyProvisioned
                : AdminBootstrapResult.AdministratorAlreadyExists;
        }

        if (await context.UserRoles.AnyAsync(link => link.RoleId == InventoryRoleCodes.SystemAdminId, cancellationToken))
        {
            return AdminBootstrapResult.AdministratorAlreadyExists;
        }

        if (existingUserId is not null)
        {
            return AdminBootstrapResult.UsernameExists;
        }

        var administratorRoleExists = await context.Roles.AnyAsync(
            role => role.Id == InventoryRoleCodes.SystemAdminId && role.NormalizedName == InventoryRoleCodes.SystemAdmin,
            cancellationToken);
        if (!administratorRoleExists)
        {
            return AdminBootstrapResult.IdentityRejected;
        }

        var admin = new InventoryUser
        {
            Id = Guid.NewGuid(),
            UserName = username,
            DisplayName = displayName,
            IsActive = true,
            MustChangePassword = true
        };

        var committed = false;
        try
        {
            var created = await users.CreateAsync(admin, password);
            if (!created.Succeeded)
            {
                return AdminBootstrapResult.IdentityRejected;
            }

            var assigned = await users.AddToRoleAsync(admin, InventoryRoleCodes.SystemAdmin);
            if (!assigned.Succeeded)
            {
                return AdminBootstrapResult.IdentityRejected;
            }

            context.AdminBootstrapRecords.Add(new AdminBootstrapRecord(admin.Id, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            committed = true;
            return AdminBootstrapResult.Provisioned;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: IdentityModelConfiguration.NormalizedUsernameIndex
               })
        {
            return AdminBootstrapResult.UsernameExists;
        }
        finally
        {
            if (!committed)
            {
                context.ChangeTracker.Clear();
            }
        }
    }
}
