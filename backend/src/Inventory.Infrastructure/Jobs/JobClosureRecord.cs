using Inventory.Application.Jobs;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobClosureRecord
{
    public Guid Id { get; init; }
    public Guid JobId { get; init; }
    public Guid OperationReceiptId { get; init; }
    public string PreviousStatus { get; init; } = string.Empty;
    public string Outcome { get; init; } = string.Empty;
    public long PreviousJobVersion { get; init; }
    public long ResultingJobVersion { get; init; }
    public long? ApprovedRevision { get; init; }
    public Guid ActorId { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public DateOnly EffectiveDate { get; init; }
    public string Reason { get; init; } = string.Empty;
    public bool InstallationConfirmed { get; init; }
    public bool CustomerHandoverConfirmed { get; init; }
    public bool MaterialReconciliationConfirmed { get; init; }
    public string? SupervisorConfirmation { get; init; }
    public string? ExternalHandoverReference { get; init; }
    public string ReviewedStateToken { get; init; } = string.Empty;
    public string ReviewedMaterials { get; init; } = "[]";
}

internal sealed class JobClosureConfiguration : IEntityTypeConfiguration<JobClosureRecord>
{
    public void Configure(EntityTypeBuilder<JobClosureRecord> map)
    {
        map.ToTable("job_closures", "ims", table =>
        {
            table.HasCheckConstraint("ck_job_closures_transition", """
                ((previous_status = 'draft' AND outcome = 'cancelled' AND approved_revision IS NULL)
                 OR (previous_status = 'active' AND outcome IN ('completed', 'cancelled') AND approved_revision IS NOT NULL))
                AND previous_job_version >= 0 AND resulting_job_version = previous_job_version + 1
                """);
            table.HasCheckConstraint("ck_job_closures_confirmation", """
                (outcome = 'completed' AND installation_confirmed AND customer_handover_confirmed
                    AND material_reconciliation_confirmed AND supervisor_confirmation IS NOT NULL
                    AND supervisor_confirmation !~ '^[[:space:][:punct:]]*$'
                    AND (external_handover_reference IS NULL OR btrim(external_handover_reference) <> ''))
                OR (outcome = 'cancelled' AND NOT installation_confirmed AND NOT customer_handover_confirmed
                    AND NOT material_reconciliation_confirmed AND supervisor_confirmation IS NULL AND external_handover_reference IS NULL)
                """);
            table.HasCheckConstraint("ck_job_closures_review", """
                reason !~ '^[[:space:][:punct:]]*$' AND reviewed_state_token ~ '^[0-9a-f]{64}$'
                AND jsonb_typeof(reviewed_materials) = 'array'
                """);
            table.HasCheckConstraint("ck_job_closures_effective_date",
                "effective_date = (recorded_at AT TIME ZONE 'Asia/Colombo')::date");
        });
        map.HasKey(row => row.Id).HasName("pk_job_closures");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.JobId).HasColumnName("job_id");
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.PreviousStatus).HasColumnName("previous_status").HasMaxLength(16);
        map.Property(row => row.Outcome).HasColumnName("outcome").HasMaxLength(16);
        map.Property(row => row.PreviousJobVersion).HasColumnName("previous_job_version");
        map.Property(row => row.ResultingJobVersion).HasColumnName("resulting_job_version");
        map.Property(row => row.ApprovedRevision).HasColumnName("approved_revision");
        map.Property(row => row.ActorId).HasColumnName("actor_id");
        map.Property(row => row.RecordedAt).HasColumnName("recorded_at");
        map.Property(row => row.EffectiveDate).HasColumnName("effective_date");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.InstallationConfirmed).HasColumnName("installation_confirmed");
        map.Property(row => row.CustomerHandoverConfirmed).HasColumnName("customer_handover_confirmed");
        map.Property(row => row.MaterialReconciliationConfirmed).HasColumnName("material_reconciliation_confirmed");
        map.Property(row => row.SupervisorConfirmation).HasColumnName("supervisor_confirmation").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.ExternalHandoverReference).HasColumnName("external_handover_reference")
            .HasMaxLength(JobClosureCommands.HandoverReferenceLength);
        map.Property(row => row.ReviewedStateToken).HasColumnName("reviewed_state_token").HasMaxLength(64);
        map.Property(row => row.ReviewedMaterials).HasColumnName("reviewed_materials").HasColumnType("jsonb");
        map.HasOne<Job>().WithOne().HasForeignKey<JobClosureRecord>(row => row.JobId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_closures_job");
        map.HasOne<OperationReceipt>().WithOne().HasForeignKey<JobClosureRecord>(row => row.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_closures_receipt");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.ActorId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_closures_actor");
        map.HasOne<JobRequirementRevision>().WithMany().HasForeignKey(row => new { row.JobId, row.ApprovedRevision })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_closures_approved_revision");
        map.HasIndex(row => row.JobId).IsUnique().HasDatabaseName("ux_job_closures_job");
        map.HasIndex(row => row.OperationReceiptId).IsUnique().HasDatabaseName("ux_job_closures_receipt");
    }
}
