using Inventory.Application.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Identity;

internal sealed class StockControlAppointment
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public string PermissionKey { get; init; } = string.Empty;
    public string AuthorityReference { get; init; } = string.Empty;
    public DateTimeOffset AppointedAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
    public string? RevocationReference { get; init; }
}

internal sealed class StockControlAppointmentConfiguration : IEntityTypeConfiguration<StockControlAppointment>
{
    public void Configure(EntityTypeBuilder<StockControlAppointment> map)
    {
        map.ToTable("stock_control_appointments", "identity", table =>
        {
            table.HasCheckConstraint("ck_stock_control_appointments_capability",
                $"permission_key IN ('{PermissionKeys.StockWriteOffRequest}', '{PermissionKeys.StockPostIssueWasteRequest}', '{PermissionKeys.DirectorDecide}')");
            table.HasCheckConstraint("ck_stock_control_appointments_evidence",
                "btrim(authority_reference) <> '' AND ((revoked_at IS NULL AND revocation_reference IS NULL) OR " +
                "(revoked_at IS NOT NULL AND revoked_at >= appointed_at AND coalesce(btrim(revocation_reference), '') <> ''))");
        });
        map.HasKey(row => row.Id);
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.UserId).HasColumnName("user_id");
        map.Property(row => row.PermissionKey).HasColumnName("permission_key").HasMaxLength(128);
        map.Property(row => row.AuthorityReference).HasColumnName("authority_reference").HasMaxLength(128);
        map.Property(row => row.AppointedAt).HasColumnName("appointed_at");
        map.Property(row => row.RevokedAt).HasColumnName("revoked_at");
        map.Property(row => row.RevocationReference).HasColumnName("revocation_reference").HasMaxLength(128);
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<InventoryPermission>().WithMany().HasForeignKey(row => row.PermissionKey).OnDelete(DeleteBehavior.Restrict);
        map.HasIndex(row => new { row.UserId, row.PermissionKey }).IsUnique()
            .HasFilter("revoked_at IS NULL").HasDatabaseName("ux_stock_control_appointments_active");
    }
}
