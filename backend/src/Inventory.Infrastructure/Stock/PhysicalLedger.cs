using Inventory.Domain.Catalogue;
using Inventory.Domain.Opening;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Stock;

internal sealed class StockPosting
{
    public Guid Id { get; init; }
    public Guid OperationReceiptId { get; init; }
    public Guid ActorId { get; init; }
    public string Kind { get; init; } = string.Empty;
    public DateOnly EffectiveDate { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public Guid? SupplierId { get; init; }
    public string? DeliveryReference { get; init; }
    public string? Reason { get; init; }
    public Guid? OpeningBatchId { get; init; }
}

internal sealed class StockMovement
{
    public Guid Id { get; init; }
    public Guid PostingId { get; init; }
    public int LineNumber { get; init; }
    public Guid MaterialId { get; init; }
    public Guid BaseUnitId { get; init; }
    public string Kind { get; init; } = string.Empty;
    public decimal QuantityDelta { get; init; }
    public string? NonJobPurpose { get; init; }
    public long PositionPhysicalVersion { get; init; }
    public Guid? OpeningLineId { get; init; }
}

internal sealed class PhysicalLedgerConfiguration :
    IEntityTypeConfiguration<StockPosting>, IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockPosting> map)
    {
        map.ToTable("stock_postings", "ims", table =>
        {
            table.HasCheckConstraint("ck_stock_postings_kind", "kind IN ('receipt', 'issue', 'in_stock_waste', 'opening')");
            table.HasCheckConstraint("ck_stock_postings_opening", "(kind = 'opening') = (opening_batch_id IS NOT NULL)");
            table.HasCheckConstraint("ck_stock_postings_reference", "kind = 'receipt' OR delivery_reference IS NULL");
            table.HasCheckConstraint("ck_stock_postings_supplier",
                "supplier_id IS NULL OR (kind = 'receipt' AND coalesce(btrim(delivery_reference), '') <> '')");
            table.HasCheckConstraint("ck_stock_postings_reason",
                "kind = 'issue' OR (kind = 'receipt' AND supplier_id IS NOT NULL) OR coalesce(btrim(reason), '') <> ''");
            table.HasCheckConstraint("ck_stock_postings_receipt_delivery",
                "kind <> 'receipt' OR coalesce(btrim(delivery_reference), '') <> ''");
            table.HasCheckConstraint("ck_stock_postings_effective_date", "effective_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
        });
        map.HasKey(row => row.Id).HasName("pk_stock_postings");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.ActorId).HasColumnName("actor_id");
        map.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(32);
        map.Property(row => row.EffectiveDate).HasColumnName("effective_date");
        map.Property(row => row.RecordedAt).HasColumnName("recorded_at");
        map.Property(row => row.SupplierId).HasColumnName("supplier_id");
        map.Property(row => row.DeliveryReference).HasColumnName("delivery_reference").HasMaxLength(128);
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(1000);
        map.Property(row => row.OpeningBatchId).HasColumnName("opening_batch_id");
        map.HasOne<OpeningBatch>().WithOne().HasForeignKey<StockPosting>(row => row.OpeningBatchId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_stock_postings_opening_batch");
        map.HasOne<OperationReceipt>().WithOne().HasForeignKey<StockPosting>(row => row.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_stock_postings_receipt");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.ActorId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_postings_actor");
        map.HasOne<Supplier>().WithMany().HasForeignKey(row => row.SupplierId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_postings_supplier");
        map.HasIndex(row => row.OperationReceiptId).IsUnique().HasDatabaseName("ux_stock_postings_receipt");
        map.HasIndex(row => new { row.EffectiveDate, row.Id }).HasDatabaseName("ix_stock_postings_effective_date");
        map.HasIndex(row => new { row.RecordedAt, row.Id }).HasDatabaseName("ix_stock_postings_recorded_at");
        map.HasIndex(row => new { row.SupplierId, row.EffectiveDate }).HasDatabaseName("ix_stock_postings_supplier_date");
    }

    public void Configure(EntityTypeBuilder<StockMovement> map)
    {
        map.ToTable("stock_movements", "ims", table =>
        {
            table.HasCheckConstraint("ck_stock_movements_revisions", "line_no > 0 AND position_physical_version > 0");
            table.HasCheckConstraint("ck_stock_movements_quantity",
                "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND " +
                "((kind IN ('receipt', 'opening') AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");
            table.HasCheckConstraint("ck_stock_movements_opening", "(kind = 'opening') = (opening_line_id IS NOT NULL)");
            table.HasCheckConstraint("ck_stock_movements_purpose",
                "(kind = 'issue' AND coalesce(btrim(non_job_purpose), '') <> '') OR (kind <> 'issue' AND non_job_purpose IS NULL)");
        });
        map.HasKey(row => row.Id).HasName("pk_stock_movements");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.PostingId).HasColumnName("posting_id");
        map.Property(row => row.LineNumber).HasColumnName("line_no");
        map.Property(row => row.MaterialId).HasColumnName("material_id");
        map.Property(row => row.BaseUnitId).HasColumnName("base_unit_id");
        map.Property(row => row.QuantityDelta).HasColumnName("quantity_delta").HasColumnType("numeric");
        map.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(32);
        map.Property(row => row.NonJobPurpose).HasColumnName("non_job_purpose").HasMaxLength(1000);
        map.Property(row => row.PositionPhysicalVersion).HasColumnName("position_physical_version");
        map.Property(row => row.OpeningLineId).HasColumnName("opening_line_id");
        map.HasOne<OpeningLine>().WithOne().HasForeignKey<StockMovement>(row => row.OpeningLineId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_stock_movements_opening_line");
        map.HasOne<StockPosting>().WithMany().HasForeignKey(row => row.PostingId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_movements_posting");
        // The migration also adds the composite material/unit FK against the existing unique index.
        // An EF alternate key would make the catalogue's base unit immutable even before first use.
        map.HasOne<Material>().WithMany().HasForeignKey(row => row.MaterialId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_stock_movements_material");
        map.HasIndex(row => new { row.PostingId, row.LineNumber }).IsUnique().HasDatabaseName("ux_stock_movements_posting_line");
        map.HasIndex(row => new { row.MaterialId, row.PositionPhysicalVersion, row.LineNumber }).HasDatabaseName("ix_stock_movements_history");
    }
}
