using Inventory.Application.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Identity;

internal sealed class PermissionModelConfiguration :
    IEntityTypeConfiguration<InventoryPermission>, IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<InventoryPermission> builder)
    {
        builder.ToTable("permissions", "identity", table =>
        {
            table.HasCheckConstraint("ck_identity_permissions_key", "key ~ '^[a-z][a-z0-9]*([.][a-z][a-z0-9]*)+$'");
            table.HasCheckConstraint("ck_identity_permissions_description", "btrim(description) <> ''");
        });
        builder.HasKey(permission => permission.Key).HasName("pk_identity_permissions");
        builder.Property(permission => permission.Key).HasColumnName("key").HasMaxLength(128);
        builder.Property(permission => permission.Description).HasColumnName("description").HasMaxLength(200).IsRequired();
        builder.HasData(PermissionCatalogue.Definitions.Select(definition => new InventoryPermission
        {
            Key = definition.Key,
            Description = definition.Description
        }));
    }

    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("role_permissions", "identity");
        builder.HasKey(mapping => new { mapping.RoleId, mapping.PermissionKey }).HasName("pk_identity_role_permissions");
        builder.Property(mapping => mapping.RoleId).HasColumnName("role_id");
        builder.Property(mapping => mapping.PermissionKey).HasColumnName("permission_key").HasMaxLength(128);
        builder.HasOne<InventoryRole>().WithMany().HasForeignKey(mapping => mapping.RoleId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_role_permissions_roles");
        builder.HasOne<InventoryPermission>().WithMany().HasForeignKey(mapping => mapping.PermissionKey)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_role_permissions_permissions");
        builder.HasIndex(mapping => mapping.PermissionKey).HasDatabaseName("ix_identity_role_permissions_permission_key");
        builder.HasData(PermissionCatalogue.Definitions.SelectMany(definition => definition.RoleCodes.Select(roleCode =>
            new RolePermission { RoleId = InventoryRoleCodes.PredefinedIds[roleCode], PermissionKey = definition.Key })));
    }
}

internal sealed class InventoryPermission
{
    public required string Key { get; init; }
    public required string Description { get; init; }
}

internal sealed class RolePermission
{
    public Guid RoleId { get; init; }
    public required string PermissionKey { get; init; }
}
