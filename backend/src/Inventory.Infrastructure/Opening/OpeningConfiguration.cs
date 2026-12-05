using Inventory.Domain.Catalogue;
using Inventory.Domain.Opening;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Stock;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Opening;

internal sealed class OpeningEstablishment
{
    public Guid MaterialId { get; init; }
    public Guid OpeningLineId { get; init; }
    public Guid OperationReceiptId { get; init; }
    public Guid? OpeningMovementId { get; init; }
    public DateTimeOffset EstablishedAt { get; init; }
}

internal sealed class OpeningConfiguration : IEntityTypeConfiguration<OpeningBatch>, IEntityTypeConfiguration<OpeningLine>,
    IEntityTypeConfiguration<OpeningEstablishment>
{
    public void Configure(EntityTypeBuilder<OpeningBatch> map)
    {
        map.ToTable("opening_batches", "ims", table =>
        {
            table.HasCheckConstraint("ck_opening_batches_version", "version >= 0");
            table.HasCheckConstraint("ck_opening_batches_date", "baseline_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
            table.HasCheckConstraint("ck_opening_batches_source",
                "btrim(source_reference) <> '' AND (source_hash IS NULL OR source_hash ~ '^[0-9a-f]{64}$')");
            // Keep the EF snapshot independent of checkout line endings.
            table.HasCheckConstraint("ck_opening_batches_submission", """
                (status = 'draft' AND submitted_by IS NULL AND submitted_at IS NULL)
                OR (status IN ('pending', 'posted', 'rejected') AND submitted_by IS NOT NULL
                    AND submitted_by = prepared_by AND submitted_at IS NOT NULL AND submitted_at >= prepared_at)
                """.ReplaceLineEndings("\n"));
            table.HasCheckConstraint("ck_opening_batches_decision", """
                (status IN ('draft', 'pending') AND decided_by IS NULL AND decided_at IS NULL
                    AND decision_reason IS NULL AND decision_operation_id IS NULL AND sign_off_reference IS NULL)
                OR (status IN ('posted', 'rejected') AND decided_by IS NOT NULL AND decided_by <> prepared_by
                    AND decided_at IS NOT NULL AND decided_at >= submitted_at AND decision_operation_id IS NOT NULL
                    AND coalesce(btrim(decision_reason), '') <> ''
                    AND ((status = 'posted' AND coalesce(btrim(sign_off_reference), '') <> '')
                        OR (status = 'rejected' AND sign_off_reference IS NULL)))
                """.ReplaceLineEndings("\n"));
        });
        map.HasKey(row => row.Id).HasName("pk_opening_batches");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.BaselineDate).HasColumnName("baseline_date");
        map.Property(row => row.SourceReference).HasColumnName("source_reference").HasMaxLength(OpeningBatch.ReferenceLength);
        map.Property(row => row.SourceHash).HasColumnName("source_hash").HasMaxLength(64);
        map.Property(row => row.Status).HasColumnName("status").HasMaxLength(16)
            .HasConversion(value => value.ToString().ToLowerInvariant(), value => Enum.Parse<OpeningStatus>(value, true));
        map.Property(row => row.PreparedBy).HasColumnName("prepared_by");
        map.Property(row => row.PreparedAt).HasColumnName("prepared_at");
        map.Property(row => row.SubmittedBy).HasColumnName("submitted_by");
        map.Property(row => row.SubmittedAt).HasColumnName("submitted_at");
        map.Property(row => row.DecidedBy).HasColumnName("decided_by");
        map.Property(row => row.DecidedAt).HasColumnName("decided_at");
        map.Property(row => row.DecisionReason).HasColumnName("decision_reason").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.SignOffReference).HasColumnName("sign_off_reference").HasMaxLength(OpeningBatch.ReferenceLength);
        map.Property(row => row.DecisionOperationId).HasColumnName("decision_operation_id");
        map.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.PreparedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_opening_batches_preparer");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.SubmittedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_opening_batches_submitter");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.DecidedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_opening_batches_decider");
        map.HasOne<OperationReceipt>().WithOne().HasForeignKey<OpeningBatch>(row => row.DecisionOperationId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_opening_batches_decision_receipt");
        map.HasIndex(row => new { row.Status, row.PreparedAt, row.Id }).HasDatabaseName("ix_opening_batches_approval_queue");
        map.HasIndex(row => new { row.PreparedAt, row.Id }).HasDatabaseName("ix_opening_batches_history");
    }

    public void Configure(EntityTypeBuilder<OpeningLine> map)
    {
        map.ToTable("opening_lines", "ims", table =>
        {
            table.HasCheckConstraint("ck_opening_lines_number", $"line_no BETWEEN 1 AND {OpeningBatch.MaximumLines}");
            table.HasCheckConstraint("ck_opening_lines_quantity", "quantity BETWEEN 0 AND 999999999999.999999 AND scale(quantity) <= 6");
            table.HasCheckConstraint("ck_opening_lines_source", "source_row_reference IS NULL OR btrim(source_row_reference) <> ''");
        });
        map.HasKey(row => row.Id).HasName("pk_opening_lines");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.BatchId).HasColumnName("batch_id");
        map.Property(row => row.LineNumber).HasColumnName("line_no");
        map.Property(row => row.MaterialId).HasColumnName("material_id");
        map.Property(row => row.BaseUnitId).HasColumnName("base_unit_id");
        map.Property(row => row.Quantity).HasColumnName("quantity").HasColumnType("numeric");
        map.Property(row => row.SourceRowReference).HasColumnName("source_row_reference").HasMaxLength(OpeningBatch.ReferenceLength);
        map.HasOne<OpeningBatch>().WithMany().HasForeignKey(row => row.BatchId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_opening_lines_batch");
        // The migration ties the historical unit to the same material using the unique index on the catalogue.
        map.HasOne<Material>().WithMany().HasForeignKey(row => row.MaterialId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_opening_lines_material");
        map.HasIndex(row => new { row.BatchId, row.MaterialId }).IsUnique().HasDatabaseName("ux_opening_lines_batch_material");
        map.HasIndex(row => new { row.BatchId, row.LineNumber }).IsUnique().HasDatabaseName("ux_opening_lines_batch_number");
        map.HasIndex(row => new { row.MaterialId, row.BatchId }).HasDatabaseName("ix_opening_lines_material_batch");
        map.HasIndex(row => row.BaseUnitId).HasDatabaseName("ix_opening_lines_unit");
        map.HasIndex(row => new { row.Id, row.MaterialId }).IsUnique().HasDatabaseName("ux_opening_lines_id_material");
    }

    public void Configure(EntityTypeBuilder<OpeningEstablishment> map)
    {
        map.ToTable("opening_establishments", "ims");
        map.HasKey(row => row.MaterialId).HasName("pk_opening_establishments");
        map.Property(row => row.MaterialId).HasColumnName("material_id").ValueGeneratedNever();
        map.Property(row => row.OpeningLineId).HasColumnName("opening_line_id");
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.OpeningMovementId).HasColumnName("opening_movement_id");
        map.Property(row => row.EstablishedAt).HasColumnName("established_at");
        map.HasOne<Material>().WithOne().HasForeignKey<OpeningEstablishment>(row => row.MaterialId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_opening_establishments_material");
        map.HasOne<OpeningLine>().WithOne().HasForeignKey<OpeningEstablishment>(row => row.OpeningLineId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_opening_establishments_line");
        map.HasOne<OperationReceipt>().WithMany().HasForeignKey(row => row.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_opening_establishments_receipt");
        map.HasOne<StockMovement>().WithOne().HasForeignKey<OpeningEstablishment>(row => row.OpeningMovementId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_opening_establishments_movement");
    }
}
