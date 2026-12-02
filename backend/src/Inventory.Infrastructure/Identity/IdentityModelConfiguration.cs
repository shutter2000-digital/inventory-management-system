using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Identity;

internal sealed class IdentityModelConfiguration :
    IEntityTypeConfiguration<InventoryUser>,
    IEntityTypeConfiguration<InventoryRole>,
    IEntityTypeConfiguration<IdentityUserRole<Guid>>,
    IEntityTypeConfiguration<IdentityUserClaim<Guid>>,
    IEntityTypeConfiguration<IdentityRoleClaim<Guid>>,
    IEntityTypeConfiguration<IdentityUserLogin<Guid>>,
    IEntityTypeConfiguration<IdentityUserToken<Guid>>,
    IEntityTypeConfiguration<AdminBootstrapRecord>
{
    private const string Schema = "identity";
    internal const string NormalizedUsernameIndex = "ux_identity_users_normalized_user_name";
    internal const int DisplayNameMaxLength = 200;
    internal const int UsernameMaxLength = 256;

    public void Configure(EntityTypeBuilder<InventoryUser> builder)
    {
        builder.ToTable("users", Schema, table =>
            table.HasCheckConstraint("ck_identity_users_authorization_version", "authorization_version >= 1"));
        builder.Property(user => user.Id).HasColumnName("id");
        builder.Property(user => user.UserName).HasColumnName("user_name").HasMaxLength(UsernameMaxLength).IsRequired();
        builder.Property(user => user.NormalizedUserName).HasColumnName("normalized_user_name").HasMaxLength(UsernameMaxLength).IsRequired();
        builder.Property(user => user.DisplayName).HasColumnName("display_name").HasMaxLength(DisplayNameMaxLength).IsRequired();
        builder.Property(user => user.Email).HasColumnName("email");
        builder.Property(user => user.NormalizedEmail).HasColumnName("normalized_email");
        builder.Property(user => user.EmailConfirmed).HasColumnName("email_confirmed");
        builder.Property(user => user.PasswordHash).HasColumnName("password_hash");
        builder.Property(user => user.SecurityStamp).HasColumnName("security_stamp");
        builder.Property(user => user.ConcurrencyStamp).HasColumnName("concurrency_stamp");
        builder.Property(user => user.PhoneNumber).HasColumnName("phone_number");
        builder.Property(user => user.PhoneNumberConfirmed).HasColumnName("phone_number_confirmed");
        builder.Property(user => user.TwoFactorEnabled).HasColumnName("two_factor_enabled");
        builder.Property(user => user.LockoutEnd).HasColumnName("lockout_end");
        builder.Property(user => user.LockoutEnabled).HasColumnName("lockout_enabled");
        builder.Property(user => user.AccessFailedCount).HasColumnName("access_failed_count");
        builder.Property(user => user.IsActive).HasColumnName("is_active");
        builder.Property(user => user.AuthorizationVersion).HasColumnName("authorization_version");
        builder.Property(user => user.MustChangePassword).HasColumnName("must_change_password");
        builder.Property(user => user.CreatedAt).HasColumnName("created_at");
        builder.Property(user => user.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(user => user.NormalizedUserName).IsUnique().HasDatabaseName(NormalizedUsernameIndex);
        builder.HasIndex(user => user.NormalizedEmail).HasDatabaseName("ix_identity_users_normalized_email");
    }

    public void Configure(EntityTypeBuilder<InventoryRole> builder)
    {
        builder.ToTable("roles", Schema);
        builder.Property(role => role.Id).HasColumnName("id");
        builder.Property(role => role.Name).HasColumnName("code").IsRequired();
        builder.Property(role => role.NormalizedName).HasColumnName("normalized_code").IsRequired();
        builder.Property(role => role.DisplayName).HasColumnName("display_name").HasMaxLength(DisplayNameMaxLength).IsRequired();
        builder.Property(role => role.ConcurrencyStamp).HasColumnName("concurrency_stamp");
        builder.HasIndex(role => role.Name).IsUnique().HasDatabaseName("ux_identity_roles_code");
        builder.HasIndex(role => role.NormalizedName).IsUnique().HasDatabaseName("ux_identity_roles_normalized_code");
        builder.HasData(InventoryRoleCodes.CreateSeedRoles());
    }

    public void Configure(EntityTypeBuilder<IdentityUserRole<Guid>> builder)
    {
        builder.ToTable("user_roles", Schema);
        builder.Property(link => link.UserId).HasColumnName("user_id");
        builder.Property(link => link.RoleId).HasColumnName("role_id");
    }

    public void Configure(EntityTypeBuilder<IdentityUserClaim<Guid>> builder)
    {
        builder.ToTable("user_claims", Schema);
        builder.Property(claim => claim.Id).HasColumnName("id");
        builder.Property(claim => claim.UserId).HasColumnName("user_id");
        builder.Property(claim => claim.ClaimType).HasColumnName("claim_type");
        builder.Property(claim => claim.ClaimValue).HasColumnName("claim_value");
    }

    public void Configure(EntityTypeBuilder<IdentityRoleClaim<Guid>> builder)
    {
        builder.ToTable("role_claims", Schema);
        builder.Property(claim => claim.Id).HasColumnName("id");
        builder.Property(claim => claim.RoleId).HasColumnName("role_id");
        builder.Property(claim => claim.ClaimType).HasColumnName("claim_type");
        builder.Property(claim => claim.ClaimValue).HasColumnName("claim_value");
    }

    public void Configure(EntityTypeBuilder<IdentityUserLogin<Guid>> builder)
    {
        builder.ToTable("user_logins", Schema);
        builder.Property(login => login.LoginProvider).HasColumnName("login_provider").HasMaxLength(128);
        builder.Property(login => login.ProviderKey).HasColumnName("provider_key").HasMaxLength(128);
        builder.Property(login => login.ProviderDisplayName).HasColumnName("provider_display_name");
        builder.Property(login => login.UserId).HasColumnName("user_id");
    }

    public void Configure(EntityTypeBuilder<IdentityUserToken<Guid>> builder)
    {
        builder.ToTable("user_tokens", Schema);
        builder.Property(token => token.UserId).HasColumnName("user_id");
        builder.Property(token => token.LoginProvider).HasColumnName("login_provider").HasMaxLength(128);
        builder.Property(token => token.Name).HasColumnName("name").HasMaxLength(128);
        builder.Property(token => token.Value).HasColumnName("value");
    }

    public void Configure(EntityTypeBuilder<AdminBootstrapRecord> builder)
    {
        builder.ToTable("admin_bootstrap", Schema, table =>
            table.HasCheckConstraint("ck_identity_admin_bootstrap_singleton", "id = 1"));
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(record => record.UserId).HasColumnName("user_id");
        builder.Property(record => record.ProvisionedAt).HasColumnName("provisioned_at");
        builder.HasOne<InventoryUser>().WithOne().HasForeignKey<AdminBootstrapRecord>(record => record.UserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
