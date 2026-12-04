using Inventory.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Transactions;

internal sealed class OperationReceipt
{
    public Guid Id { get; init; }
    public Guid ActorId { get; init; }
    public Guid ClientOperationId { get; init; }
    public string Action { get; init; } = string.Empty;
    public string PayloadHash { get; init; } = string.Empty;
    public short HashVersion { get; init; }
    public string? ResultMetadata { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CommittedAt { get; init; }
}

internal sealed class OperationReceiptConfiguration : IEntityTypeConfiguration<OperationReceipt>
{
    public void Configure(EntityTypeBuilder<OperationReceipt> map)
    {
        map.ToTable("operation_receipts", "control", table =>
        {
            table.HasCheckConstraint("ck_operation_receipts_hash", "payload_hash ~ '^[0-9a-f]{64}$' AND hash_version > 0");
            table.HasCheckConstraint("ck_operation_receipts_outcome",
                "(result_metadata IS NULL AND committed_at IS NULL) OR " +
                "(result_metadata IS NOT NULL AND jsonb_typeof(result_metadata) = 'object' AND committed_at >= created_at AND committed_at IS NOT NULL)");
        });
        map.HasKey(row => row.Id).HasName("pk_operation_receipts");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.ActorId).HasColumnName("actor_id");
        map.Property(row => row.ClientOperationId).HasColumnName("client_operation_id");
        map.Property(row => row.Action).HasColumnName("action").HasMaxLength(128);
        map.Property(row => row.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64);
        map.Property(row => row.HashVersion).HasColumnName("hash_version");
        map.Property(row => row.ResultMetadata).HasColumnName("result_metadata").HasColumnType("jsonb");
        map.Property(row => row.CreatedAt).HasColumnName("created_at");
        map.Property(row => row.CommittedAt).HasColumnName("committed_at");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.ActorId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_operation_receipts_actor");
        map.HasIndex(row => new { row.ActorId, row.ClientOperationId }).IsUnique().HasDatabaseName("ux_operation_receipts_actor_key");
        map.HasIndex(row => new { row.CreatedAt, row.Id }).HasDatabaseName("ix_operation_receipts_created");
    }
}

internal sealed class AuditEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ActorId { get; init; }
    public Guid? OperationReceiptId { get; init; }
    public string Scope { get; init; } = "security";
    public string Action { get; init; } = string.Empty;
    public string TargetType { get; init; } = string.Empty;
    public string? TargetId { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public string? Reason { get; init; }
    public Guid? CorrelationId { get; init; }
    public string? BeforeData { get; init; }
    public string? AfterData { get; init; }
    public string? RelatedRefs { get; init; }
}
