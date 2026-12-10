using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Stock;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobReservationConfiguration :
    IEntityTypeConfiguration<Reservation>, IEntityTypeConfiguration<ReservationEvent>
{
    public void Configure(EntityTypeBuilder<Reservation> map)
    {
        map.ToTable("reservations", "ims", table =>
        {
            table.HasCheckConstraint("ck_reservations_quantities", """
                allocated_quantity > 0 AND allocated_quantity <= 999999999999.999999 AND scale(allocated_quantity) <= 6
                AND remaining_quantity >= 0 AND remaining_quantity <= allocated_quantity AND scale(remaining_quantity) <= 6
                """);
            table.HasCheckConstraint("ck_reservations_version", "version >= 0");
        });
        map.HasKey(row => row.Id).HasName("pk_reservations");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.RequirementId).HasColumnName("requirement_id");
        map.Property(row => row.JobId).HasColumnName("job_id");
        map.Property(row => row.MaterialId).HasColumnName("material_id");
        map.Property(row => row.AllocatedQuantity).HasColumnName("allocated_quantity").HasColumnType("numeric");
        map.Property(row => row.RemainingQuantity).HasColumnName("remaining_quantity").HasColumnType("numeric");
        map.Property(row => row.CreatedBy).HasColumnName("created_by");
        map.Property(row => row.CreatedAt).HasColumnName("created_at");
        map.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        map.Ignore(row => row.IsOutstanding);
        map.Ignore(row => row.SettledQuantity);

        map.HasOne<JobRequirement>().WithMany()
            .HasForeignKey(row => new { row.RequirementId, row.JobId, row.MaterialId })
            .HasPrincipalKey(row => new { row.Id, row.JobId, row.MaterialId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_reservations_requirement_scope");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_reservations_created_by");

        map.HasIndex(row => new { row.RequirementId, row.Id }, "ix_reservations_requirement");
        map.HasIndex(row => new { row.JobId, row.CreatedAt, row.Id }, "ix_reservations_job_created");
        map.HasIndex(row => new { row.RequirementId, row.Id }, "ix_reservations_requirement_outstanding")
            .HasFilter("remaining_quantity > 0");
        map.HasIndex(row => new { row.JobId, row.Id }, "ix_reservations_job_outstanding")
            .HasFilter("remaining_quantity > 0");
        map.HasIndex(row => new { row.MaterialId, row.Id }, "ix_reservations_material_outstanding")
            .HasFilter("remaining_quantity > 0");
        map.HasIndex(row => row.CreatedBy, "ix_reservations_created_by");
    }

    public void Configure(EntityTypeBuilder<ReservationEvent> map)
    {
        map.ToTable("reservation_events", "ims", table =>
        {
            table.HasCheckConstraint("ck_reservation_events_kind", "kind IN ('allocated', 'released', 'consumed')");
            table.HasCheckConstraint("ck_reservation_events_number", "event_no > 0 AND position_version > 0");
            table.HasCheckConstraint("ck_reservation_events_quantity",
                "quantity > 0 AND quantity <= 999999999999.999999 AND scale(quantity) <= 6");
            table.HasCheckConstraint("ck_reservation_events_effective_date",
                "effective_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
            table.HasCheckConstraint("ck_reservation_events_reason",
                "(kind = 'released' AND coalesce(btrim(reason), '') <> '') OR (kind IN ('allocated', 'consumed') AND (reason IS NULL OR btrim(reason) <> ''))");
            table.HasCheckConstraint("ck_reservation_events_issue_movement",
                "(kind = 'consumed') = (issue_movement_id IS NOT NULL)");
        });
        map.HasKey(row => row.Id).HasName("pk_reservation_events");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.ReservationId).HasColumnName("reservation_id");
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.EventNo).HasColumnName("event_no");
        map.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(32)
            .HasConversion(value => ReservationEventKinds.ToDatabaseValue(value), value => ReservationEventKinds.ParseDatabaseValue(value));
        map.Property(row => row.Quantity).HasColumnName("quantity").HasColumnType("numeric");
        map.Property(row => row.PositionVersion).HasColumnName("position_version");
        map.Property(row => row.ActorId).HasColumnName("actor_id");
        map.Property(row => row.RecordedAt).HasColumnName("recorded_at");
        map.Property(row => row.EffectiveDate).HasColumnName("effective_date");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.IssueMovementId).HasColumnName("issue_movement_id");

        map.HasOne<Reservation>().WithMany().HasForeignKey(row => row.ReservationId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_reservation_events_reservation");
        map.HasOne<StockMovement>().WithMany().HasForeignKey(row => row.IssueMovementId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_reservation_events_issue_movement");
        map.HasOne<OperationReceipt>().WithMany().HasForeignKey(row => row.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_reservation_events_receipt");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.ActorId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_reservation_events_actor");

        map.HasIndex(row => new { row.OperationReceiptId, row.EventNo }).IsUnique()
            .HasDatabaseName("ux_reservation_events_receipt_no");
        map.HasIndex(row => row.ReservationId).IsUnique().HasFilter("kind = 'allocated'")
            .HasDatabaseName("ux_reservation_events_allocated");
        map.HasIndex(row => new { row.IssueMovementId, row.ReservationId }).IsUnique().HasFilter("kind = 'consumed'")
            .HasDatabaseName("ux_reservation_events_issue_reservation");
        map.HasIndex(row => row.IssueMovementId, "ix_reservation_events_issue_movement")
            .HasFilter("issue_movement_id IS NOT NULL");
        map.HasIndex(row => new { row.ReservationId, row.RecordedAt, row.EventNo, row.Id })
            .HasDatabaseName("ix_reservation_events_reservation");
        map.HasIndex(row => new { row.PositionVersion, row.ReservationId })
            .HasDatabaseName("ix_reservation_events_position");
        map.HasIndex(row => new { row.EffectiveDate, row.Id })
            .HasDatabaseName("ix_reservation_events_effective_date");
        map.HasIndex(row => row.ActorId).HasDatabaseName("ix_reservation_events_actor");
    }
}
