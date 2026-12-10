using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Transactions;
using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Stock;

internal sealed class IssueDisposition
{
    public const string ReusableReturn = "reusable_return";
    public const string PostIssueWaste = "post_issue_waste";

    public Guid Id { get; init; }
    public Guid IssueMovementId { get; init; }
    public Guid OperationReceiptId { get; init; }
    public int EventNo { get; init; }
    public string Kind { get; init; } = ReusableReturn;
    public decimal QuantityDelta { get; init; }
    public Guid? ReturnMovementId { get; init; }
    public Guid? WasteRequestId { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public DateOnly EffectiveDate { get; init; }
    public Guid ActorId { get; init; }
    public string Reason { get; init; } = string.Empty;
}

internal sealed class IssueDispositionConfiguration : IEntityTypeConfiguration<IssueDisposition>
{
    public void Configure(EntityTypeBuilder<IssueDisposition> map)
    {
        map.ToTable("issue_dispositions", "ims", table =>
        {
            table.HasCheckConstraint("ck_issue_dispositions_kind",
                "(kind = 'reusable_return' AND return_movement_id IS NOT NULL AND waste_request_id IS NULL) OR " +
                "(kind = 'post_issue_waste' AND return_movement_id IS NULL AND waste_request_id IS NOT NULL)");
            table.HasCheckConstraint("ck_issue_dispositions_quantity",
                "quantity_delta > 0 AND quantity_delta <= 999999999999.999999 AND scale(quantity_delta) <= 6");
            table.HasCheckConstraint("ck_issue_dispositions_references", "event_no > 0 AND issue_movement_id <> return_movement_id");
            table.HasCheckConstraint("ck_issue_dispositions_reason", "reason !~ '^[[:space:][:punct:]]*$'");
            table.HasCheckConstraint("ck_issue_dispositions_effective_date",
                "effective_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
        });
        map.HasKey(row => row.Id).HasName("pk_issue_dispositions");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.IssueMovementId).HasColumnName("issue_movement_id");
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.EventNo).HasColumnName("event_no");
        map.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(32);
        map.Property(row => row.QuantityDelta).HasColumnName("quantity_delta").HasColumnType("numeric");
        map.Property(row => row.ReturnMovementId).HasColumnName("return_movement_id");
        map.Property(row => row.WasteRequestId).HasColumnName("waste_request_id");
        map.Property(row => row.RecordedAt).HasColumnName("recorded_at");
        map.Property(row => row.EffectiveDate).HasColumnName("effective_date");
        map.Property(row => row.ActorId).HasColumnName("actor_id");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(1000);
        map.HasOne<StockMovement>().WithMany().HasForeignKey(row => row.IssueMovementId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_issue_dispositions_issue");
        map.HasOne<StockMovement>().WithOne().HasForeignKey<IssueDisposition>(row => row.ReturnMovementId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_issue_dispositions_return");
        map.HasOne<PostIssueWasteRequest>().WithOne().HasForeignKey<IssueDisposition>(row => row.WasteRequestId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_issue_dispositions_waste_request");
        map.HasOne<OperationReceipt>().WithMany().HasForeignKey(row => row.OperationReceiptId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_issue_dispositions_receipt");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.ActorId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_issue_dispositions_actor");
        map.HasIndex(row => new { row.OperationReceiptId, row.EventNo }).IsUnique().HasDatabaseName("ux_issue_dispositions_event");
        map.HasIndex(row => row.ReturnMovementId).IsUnique().HasDatabaseName("ux_issue_dispositions_return");
        map.HasIndex(row => row.WasteRequestId).IsUnique().HasDatabaseName("ux_issue_dispositions_waste_request");
        map.HasIndex(row => new { row.IssueMovementId, row.RecordedAt, row.EventNo, row.Id })
            .HasDatabaseName("ix_issue_dispositions_history");
    }
}
