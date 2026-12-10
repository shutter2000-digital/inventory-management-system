using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Stock;

internal sealed class StockReconciliationConfiguration :
    IEntityTypeConfiguration<StockCount>, IEntityTypeConfiguration<AdjustmentRequest>
{
    public void Configure(EntityTypeBuilder<StockCount> map)
    {
        map.ToTable("stock_counts", "ims", table =>
        {
            table.HasCheckConstraint("ck_stock_counts_quantity", """
                quantity_precision BETWEEN 0 AND 6 AND physical_version_at_count >= 0
                AND observed_quantity BETWEEN 0 AND 999999999999.999999
                AND expected_on_hand BETWEEN 0 AND 999999999999.999999
                AND scale(observed_quantity) <= quantity_precision AND scale(expected_on_hand) <= quantity_precision
                """);
            table.HasCheckConstraint("ck_stock_counts_time", "counted_at = recorded_at");
        });
        map.HasKey(row => row.Id).HasName("pk_stock_counts");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.MaterialId).HasColumnName("material_id");
        map.Property(row => row.BaseUnitId).HasColumnName("base_unit_id");
        map.Property(row => row.QuantityPrecision).HasColumnName("quantity_precision");
        map.Property(row => row.ObservedQuantity).HasColumnName("observed_quantity").HasColumnType("numeric");
        map.Property(row => row.ExpectedOnHand).HasColumnName("expected_on_hand").HasColumnType("numeric");
        map.Property(row => row.PhysicalVersionAtCount).HasColumnName("physical_version_at_count");
        map.Property(row => row.CountedBy).HasColumnName("counted_by");
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.CountedAt).HasColumnName("counted_at");
        map.Property(row => row.RecordedAt).HasColumnName("recorded_at");
        map.Property(row => row.Notes).HasColumnName("notes").HasMaxLength(CatalogueText.NotesLength);
        map.Ignore(row => row.Difference);
        map.HasOne<Material>().WithMany().HasForeignKey(row => row.MaterialId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_counts_material");
        map.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(row => row.BaseUnitId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_counts_unit");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.CountedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_counts_actor");
        map.HasOne<OperationReceipt>().WithOne().HasForeignKey<StockCount>(row => row.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_stock_counts_receipt");
        map.HasIndex(row => row.OperationReceiptId).IsUnique().HasDatabaseName("ux_stock_counts_receipt");
        map.HasIndex(row => new { row.MaterialId, row.RecordedAt, row.Id }).HasDatabaseName("ix_stock_counts_material_date");
        map.HasIndex(row => new { row.RecordedAt, row.Id }).HasDatabaseName("ix_stock_counts_date");
    }

    public void Configure(EntityTypeBuilder<AdjustmentRequest> map)
    {
        map.ToTable("adjustment_requests", "ims", table =>
        {
            table.HasCheckConstraint("ck_adjustment_requests_quantity",
                "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND quantity_delta <> 0 AND scale(quantity_delta) <= 6");
            table.HasCheckConstraint("ck_adjustment_requests_reason", "reason !~ '^[[:space:][:punct:]]*$'");
            table.HasCheckConstraint("ck_adjustment_requests_decision", """
                (status = 'pending' AND version = 0 AND decided_by IS NULL AND decided_at IS NULL
                    AND decision_reason IS NULL AND decision_operation_id IS NULL)
                OR (status IN ('posted', 'rejected') AND version = 1 AND decided_by IS NOT NULL AND decided_by <> requested_by
                    AND decided_at IS NOT NULL AND decision_reason IS NOT NULL AND decision_reason !~ '^[[:space:][:punct:]]*$'
                    AND decision_operation_id IS NOT NULL)
                """);
        });
        map.HasKey(row => row.Id).HasName("pk_adjustment_requests");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.CountId).HasColumnName("count_id");
        map.Property(row => row.QuantityDelta).HasColumnName("quantity_delta").HasColumnType("numeric");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.Status).HasColumnName("status").HasMaxLength(16);
        map.Property(row => row.RequestedBy).HasColumnName("requested_by");
        map.Property(row => row.RequestOperationId).HasColumnName("request_operation_id");
        map.Property(row => row.RequestedAt).HasColumnName("requested_at");
        map.Property(row => row.DecidedBy).HasColumnName("decided_by");
        map.Property(row => row.DecisionOperationId).HasColumnName("decision_operation_id");
        map.Property(row => row.DecidedAt).HasColumnName("decided_at");
        map.Property(row => row.DecisionReason).HasColumnName("decision_reason").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        map.HasOne<StockCount>().WithMany().HasForeignKey(row => row.CountId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_adjustment_requests_count");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.RequestedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_adjustment_requests_requester");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.DecidedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_adjustment_requests_reviewer");
        map.HasOne<OperationReceipt>().WithOne().HasForeignKey<AdjustmentRequest>(row => row.RequestOperationId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_adjustment_requests_request_receipt");
        map.HasOne<OperationReceipt>().WithOne().HasForeignKey<AdjustmentRequest>(row => row.DecisionOperationId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_adjustment_requests_decision_receipt");
        map.HasIndex(row => row.RequestOperationId).IsUnique().HasDatabaseName("ux_adjustment_requests_request_receipt");
        map.HasIndex(row => row.DecisionOperationId).IsUnique().HasDatabaseName("ux_adjustment_requests_decision_receipt");
        map.HasIndex(row => row.CountId).IsUnique().HasFilter("status IN ('pending', 'posted')")
            .HasDatabaseName("ux_adjustment_requests_open_count");
        map.HasIndex(row => new { row.Status, row.RequestedAt, row.Id }).HasDatabaseName("ix_adjustment_requests_queue");
        map.HasIndex(row => new { row.RequestedAt, row.Id }).HasDatabaseName("ix_adjustment_requests_date");
    }
}
