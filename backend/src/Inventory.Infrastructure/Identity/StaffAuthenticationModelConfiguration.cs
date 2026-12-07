using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Identity;

internal sealed class StaffAuthenticationModelConfiguration :
    IEntityTypeConfiguration<StaffSessionRecord>,
    IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<StaffSessionRecord> builder)
    {
        builder.ToTable("sessions", "identity", table =>
        {
            table.HasCheckConstraint("ck_identity_sessions_ticket_key_hash", "ticket_key_hash ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_identity_sessions_authorization_version", "authorization_version >= 1");
            table.HasCheckConstraint("ck_identity_sessions_expiry",
                "created_at <= last_seen_at AND last_seen_at < idle_expires_at AND idle_expires_at <= absolute_expires_at");
            table.HasCheckConstraint("ck_identity_sessions_revocation",
                "(revoked_at IS NULL) = (revoked_reason IS NULL) AND (revoked_at IS NULL OR revoked_at >= created_at)");
        });
        builder.HasKey(session => session.Id).HasName("pk_identity_sessions");
        builder.Property(session => session.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(session => session.UserId).HasColumnName("user_id");
        builder.Property(session => session.TicketKeyHash).HasColumnName("ticket_key_hash").HasMaxLength(64).IsRequired();
        builder.Property(session => session.AuthorizationVersion).HasColumnName("authorization_version");
        builder.Property(session => session.CreatedAt).HasColumnName("created_at");
        builder.Property(session => session.LastSeenAt).HasColumnName("last_seen_at");
        builder.Property(session => session.IdleExpiresAt).HasColumnName("idle_expires_at");
        builder.Property(session => session.AbsoluteExpiresAt).HasColumnName("absolute_expires_at");
        builder.Property(session => session.RevokedAt).HasColumnName("revoked_at");
        builder.Property(session => session.RevokedReason).HasColumnName("revoked_reason").HasMaxLength(64);
        builder.HasOne(session => session.User).WithMany().HasForeignKey(session => session.UserId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_identity_sessions_users");
        builder.HasIndex(session => session.TicketKeyHash).IsUnique().HasDatabaseName("ux_identity_sessions_ticket_key_hash");
        builder.HasIndex(session => new { session.UserId, session.RevokedAt }).HasDatabaseName("ix_identity_sessions_user_revocation");
        builder.HasIndex(session => session.IdleExpiresAt).HasDatabaseName("ix_identity_sessions_idle_expiry");
        builder.HasIndex(session => session.AbsoluteExpiresAt).HasDatabaseName("ix_identity_sessions_absolute_expiry");
    }

    public void Configure(EntityTypeBuilder<AuditEvent> builder)
    {
        builder.ToTable("audit_events", "control", table =>
            table.HasCheckConstraint("ck_control_audit_events_scope",
                "scope = 'security' OR (scope = 'business' AND actor_id IS NOT NULL AND operation_receipt_id IS NOT NULL)"));
        builder.HasKey(entry => entry.Id).HasName("pk_control_audit_events");
        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entry => entry.ActorId).HasColumnName("actor_id");
        builder.Property(entry => entry.OperationReceiptId).HasColumnName("operation_receipt_id");
        builder.Property(entry => entry.Scope).HasColumnName("scope").HasMaxLength(16).IsRequired();
        builder.Property(entry => entry.Action).HasColumnName("action").HasMaxLength(128).IsRequired();
        builder.Property(entry => entry.TargetType).HasColumnName("target_type").HasMaxLength(64).IsRequired();
        builder.Property(entry => entry.TargetId).HasColumnName("target_id").HasMaxLength(128);
        builder.Property(entry => entry.RecordedAt).HasColumnName("recorded_at");
        builder.Property(entry => entry.Reason).HasColumnName("reason").HasMaxLength(1000);
        builder.Property(entry => entry.CorrelationId).HasColumnName("correlation_id");
        builder.Property(entry => entry.BeforeData).HasColumnName("before_data").HasColumnType("jsonb");
        builder.Property(entry => entry.AfterData).HasColumnName("after_data").HasColumnType("jsonb");
        builder.Property(entry => entry.RelatedRefs).HasColumnName("related_refs").HasColumnType("jsonb");
        builder.HasOne<InventoryUser>().WithMany().HasForeignKey(entry => entry.ActorId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_control_audit_events_actor");
        builder.HasOne<OperationReceipt>().WithMany().HasForeignKey(entry => entry.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_control_audit_events_receipt");
        builder.HasIndex(entry => entry.OperationReceiptId).HasDatabaseName("ix_control_audit_events_receipt");
        builder.HasIndex(entry => entry.RecordedAt).HasDatabaseName("ix_control_audit_events_recorded");
        // Supports the scope-filtered audit views' newest-first paging.
        builder.HasIndex(entry => new { entry.Scope, entry.RecordedAt, entry.Id }).HasDatabaseName("ix_control_audit_events_scope_recorded");
    }
}
