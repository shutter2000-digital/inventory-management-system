using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobConfiguration :
    IEntityTypeConfiguration<Job>, IEntityTypeConfiguration<JobRequirement>,
    IEntityTypeConfiguration<JobRequirementRevision>, IEntityTypeConfiguration<JobRequirementRevisionLine>
{
    public void Configure(EntityTypeBuilder<Job> map)
    {
        map.ToTable("jobs", "ims", table =>
        {
            table.HasCheckConstraint("ck_jobs_identity",
                "btrim(external_reference) <> '' AND btrim(external_reference_key) <> '' AND btrim(title) <> ''");
            table.HasCheckConstraint("ck_jobs_lifecycle", """
                status IN ('draft', 'active', 'completed', 'cancelled')
                AND (original_approved_revision IS NULL) = (current_approved_revision IS NULL)
                AND (status <> 'draft' OR original_approved_revision IS NULL)
                AND (status NOT IN ('active', 'completed') OR original_approved_revision IS NOT NULL)
                """);
            table.HasCheckConstraint("ck_jobs_revisions", """
                version >= 0 AND current_requirement_revision > 0
                AND (original_approved_revision IS NULL OR
                    (original_approved_revision > 0 AND original_approved_revision <= current_approved_revision
                    AND current_approved_revision <= current_requirement_revision))
                """);
        });
        map.HasKey(row => row.Id).HasName("pk_jobs");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.Reference).HasColumnName("external_reference").HasMaxLength(Job.ReferenceLength);
        map.Property(row => row.ReferenceKey).HasColumnName("external_reference_key").HasMaxLength(Job.ReferenceLength).UseCollation("C");
        map.Property(row => row.Title).HasColumnName("title").HasMaxLength(Job.TitleLength);
        map.Property(row => row.Status).HasColumnName("status").HasMaxLength(16)
            .HasConversion(value => value.ToString().ToLowerInvariant(), value => Enum.Parse<JobStatus>(value, true))
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        map.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        map.Property(row => row.CurrentRequirementRevision).HasColumnName("current_requirement_revision");
        map.Property(row => row.OriginalApprovedRevision).HasColumnName("original_approved_revision")
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        map.Property(row => row.CurrentApprovedRevision).HasColumnName("current_approved_revision")
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        map.Property(row => row.CreatedBy).HasColumnName("created_by");
        map.Property(row => row.CreatedAt).HasColumnName("created_at");
        map.Property(row => row.UpdatedBy).HasColumnName("updated_by");
        map.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_jobs_created_by");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.UpdatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_jobs_updated_by");
        map.HasIndex(row => row.ReferenceKey).IsUnique().HasDatabaseName("ux_jobs_external_reference_key");
        map.HasIndex(row => new { row.UpdatedAt, row.Id }).HasDatabaseName("ix_jobs_updated_at");
        // Deferred same-job revision pointer FKs are installed in the migration. Keeping them
        // out of EF's write dependency graph lets a new job and its first revision be staged together.
    }

    public void Configure(EntityTypeBuilder<JobRequirement> map)
    {
        map.ToTable("job_requirements", "ims", table =>
            table.HasCheckConstraint("ck_job_requirements_precision", "quantity_precision BETWEEN 0 AND 6"));
        map.HasKey(row => row.Id).HasName("pk_job_requirements");
        map.HasAlternateKey(row => new { row.JobId, row.Id }).HasName("ak_job_requirements_job_id_id");
        map.HasAlternateKey(row => new { row.Id, row.MaterialId }).HasName("ak_job_requirements_id_material");
        map.HasAlternateKey(row => new { row.Id, row.JobId, row.MaterialId }).HasName("ak_job_requirements_identity_scope");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.JobId).HasColumnName("job_id");
        map.Property(row => row.MaterialId).HasColumnName("material_id");
        map.Property(row => row.BaseUnitId).HasColumnName("base_unit_id");
        map.Property(row => row.QuantityPrecision).HasColumnName("quantity_precision");
        map.HasIndex(row => new { row.JobId, row.MaterialId }).IsUnique().HasDatabaseName("ux_job_requirements_job_material");
        map.HasOne<Job>().WithMany().HasForeignKey(row => row.JobId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirements_jobs");
        map.HasOne<Material>().WithMany().HasForeignKey(row => row.MaterialId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirements_materials");
        map.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(row => row.BaseUnitId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirements_units_of_measure");
    }

    public void Configure(EntityTypeBuilder<JobRequirementRevision> map)
    {
        map.ToTable("job_requirement_revisions", "ims", table =>
        {
            table.HasCheckConstraint("ck_job_requirement_revisions_number", "revision > 0 AND line_count BETWEEN 0 AND 100");
            table.HasCheckConstraint("ck_job_requirement_revisions_evidence", """
                (approved_by IS NULL) = (approved_at IS NULL)
                AND (approved_at IS NULL OR approved_at >= created_at)
                AND (revision = 1 OR coalesce(btrim(reason), '') <> '')
                """);
            table.HasCheckConstraint("ck_job_requirement_revisions_sign_off",
                "sign_off_reference IS NULL OR (approved_by IS NOT NULL AND btrim(sign_off_reference) <> '')");
        });
        map.HasKey(row => new { row.JobId, row.Revision }).HasName("pk_job_requirement_revisions");
        map.Property(row => row.JobId).HasColumnName("job_id");
        map.Property(row => row.Revision).HasColumnName("revision");
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.CreatedBy).HasColumnName("created_by");
        map.Property(row => row.CreatedAt).HasColumnName("created_at");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(CatalogueText.NotesLength);
        map.Property(row => row.LineCount).HasColumnName("line_count");
        map.Property(row => row.ApprovedBy).HasColumnName("approved_by")
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        map.Property(row => row.ApprovedAt).HasColumnName("approved_at")
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        map.Property(row => row.SignOffReference).HasColumnName("sign_off_reference")
            .HasMaxLength(Reservation.SignOffReferenceLength)
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        map.HasIndex(row => row.OperationReceiptId).IsUnique().HasDatabaseName("ux_job_requirement_revisions_receipt");
        map.HasOne<Job>().WithMany().HasForeignKey(row => row.JobId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirement_revisions_jobs");
        map.HasOne<OperationReceipt>().WithMany().HasForeignKey(row => row.OperationReceiptId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirement_revisions_receipts");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirement_revisions_created_by");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.ApprovedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirement_revisions_approved_by");
    }

    public void Configure(EntityTypeBuilder<JobRequirementRevisionLine> map)
    {
        map.ToTable("job_requirement_revision_lines", "ims", table =>
        {
            table.HasCheckConstraint("ck_job_requirement_lines_quantity",
                "required_quantity > 0 AND required_quantity <= 999999999999.999999 AND scale(required_quantity) <= 6");
            table.HasCheckConstraint("ck_job_requirement_lines_version", "requirement_version BETWEEN 1 AND revision");
        });
        map.HasKey(row => new { row.JobId, row.Revision, row.RequirementId }).HasName("pk_job_requirement_revision_lines");
        map.Property(row => row.JobId).HasColumnName("job_id");
        map.Property(row => row.Revision).HasColumnName("revision");
        map.Property(row => row.RequirementId).HasColumnName("requirement_id");
        map.Property(row => row.RequiredQuantity).HasColumnName("required_quantity").HasColumnType("numeric");
        map.Property(row => row.RequirementVersion).HasColumnName("requirement_version");
        map.HasOne<JobRequirementRevision>().WithMany().HasForeignKey(row => new { row.JobId, row.Revision })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirement_lines_revision");
        map.HasOne<JobRequirement>().WithMany().HasForeignKey(row => new { row.JobId, row.RequirementId })
            .HasPrincipalKey(row => new { row.JobId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_requirement_lines_identity");
    }
}
