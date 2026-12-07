using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Identity;

/// <summary>A one-time password setup or reset link. Only the SHA-256 hash of the emailed secret is stored.</summary>
internal sealed class StaffRecoveryToken
{
    internal const string Enrollment = "enrollment";
    internal const string Reset = "reset";

    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public string Purpose { get; init; } = string.Empty;
    public string TokenHash { get; init; } = string.Empty;
    public Guid IssuedBy { get; init; }
    public DateTimeOffset IssuedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? ConsumedAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
}

internal sealed class StaffRecoveryTokenConfiguration : IEntityTypeConfiguration<StaffRecoveryToken>
{
    public void Configure(EntityTypeBuilder<StaffRecoveryToken> builder)
    {
        builder.ToTable("recovery_tokens", "identity", table =>
        {
            table.HasCheckConstraint("ck_identity_recovery_tokens_purpose", "purpose IN ('enrollment', 'reset')");
            table.HasCheckConstraint("ck_identity_recovery_tokens_hash", "token_hash ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_identity_recovery_tokens_expiry", "expires_at > issued_at");
            table.HasCheckConstraint("ck_identity_recovery_tokens_closed",
                "(consumed_at IS NULL OR revoked_at IS NULL) AND (consumed_at IS NULL OR consumed_at >= issued_at)"
                + " AND (revoked_at IS NULL OR revoked_at >= issued_at)");
        });
        builder.HasKey(token => token.Id).HasName("pk_identity_recovery_tokens");
        builder.Property(token => token.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(token => token.UserId).HasColumnName("user_id");
        builder.Property(token => token.Purpose).HasColumnName("purpose").HasMaxLength(16).IsRequired();
        builder.Property(token => token.TokenHash).HasColumnName("token_hash").HasMaxLength(64).IsRequired();
        builder.Property(token => token.IssuedBy).HasColumnName("issued_by");
        builder.Property(token => token.IssuedAt).HasColumnName("issued_at");
        builder.Property(token => token.ExpiresAt).HasColumnName("expires_at");
        builder.Property(token => token.ConsumedAt).HasColumnName("consumed_at");
        builder.Property(token => token.RevokedAt).HasColumnName("revoked_at");
        builder.HasOne<InventoryUser>().WithMany().HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_recovery_tokens_user");
        builder.HasOne<InventoryUser>().WithMany().HasForeignKey(token => token.IssuedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_recovery_tokens_issuer");
        builder.HasIndex(token => token.TokenHash).IsUnique().HasDatabaseName("ux_identity_recovery_tokens_hash");
        // At most one open link per account: issuing a new one revokes the previous link first.
        builder.HasIndex(token => token.UserId).IsUnique().HasFilter("consumed_at IS NULL AND revoked_at IS NULL")
            .HasDatabaseName("ux_identity_recovery_tokens_open");
        builder.HasIndex(token => token.IssuedBy).HasDatabaseName("ix_identity_recovery_tokens_issuer");
    }
}
