using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Stock;

internal sealed class StockControlConfiguration :
    IEntityTypeConfiguration<StockControlRequest>, IEntityTypeConfiguration<StockWriteOffRequest>,
    IEntityTypeConfiguration<PostIssueWasteRequest>, IEntityTypeConfiguration<StockControlDecision>,
    IEntityTypeConfiguration<StockWriteOffDecision>, IEntityTypeConfiguration<PostIssueWasteDecision>
{
    public void Configure(EntityTypeBuilder<StockControlRequest> map)
    {
        map.UseTpcMappingStrategy();
        map.HasKey(row => row.Id);
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.MaterialId).HasColumnName("material_id");
        map.Property(row => row.BaseUnitId).HasColumnName("base_unit_id");
        map.Property(row => row.QuantityPrecision).HasColumnName("quantity_precision");
        map.Property(row => row.Quantity).HasColumnName("quantity").HasColumnType("numeric");
        map.Property(row => row.RequestedBy).HasColumnName("requested_by");
        map.Property(row => row.RequestedAt).HasColumnName("requested_at");
        map.Property(row => row.RequestOperationId).HasColumnName("request_operation_id");
        map.Property(row => row.SupersedesRequestId).HasColumnName("supersedes_request_id");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(1000);
        map.Property(row => row.EvidenceKind).HasColumnName("evidence_kind").HasMaxLength(32);
        map.Property(row => row.EvidenceReference).HasColumnName("evidence_reference").HasMaxLength(128);
        map.Property(row => row.Status).HasColumnName("status").HasMaxLength(16);
        map.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        map.HasOne<Material>().WithMany().HasForeignKey(row => row.MaterialId).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(row => row.BaseUnitId).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<OperationReceipt>().WithMany().HasForeignKey(row => row.RequestOperationId).OnDelete(DeleteBehavior.Restrict);
        map.HasIndex(row => row.RequestOperationId).IsUnique();
        map.HasIndex(row => row.SupersedesRequestId).IsUnique();
        map.HasIndex(row => new { row.Status, row.RequestedAt, row.Id });
        map.HasIndex(row => new { row.RequestedBy, row.RequestedAt, row.Id });
        map.HasIndex(row => new { row.MaterialId, row.Status });
    }

    public void Configure(EntityTypeBuilder<StockWriteOffRequest> map)
    {
        map.ToTable("stock_write_off_requests", "ims", table =>
        {
            RequestChecks(table, "write_off");
            table.HasCheckConstraint("ck_write_off_basis",
                "stock_version >= physical_version AND physical_version >= 0 AND reviewed_on_hand >= reviewed_reserved " +
                "AND reviewed_reserved >= 0 AND quantity <= reviewed_on_hand");
            table.HasCheckConstraint("ck_write_off_inspection", "inspection_note !~ '^[[:space:][:punct:]]*$'");
        });
        map.Property(row => row.ReviewedOnHand).HasColumnName("reviewed_on_hand").HasColumnType("numeric");
        map.Property(row => row.ReviewedReserved).HasColumnName("reviewed_reserved").HasColumnType("numeric");
        map.Property(row => row.StockVersion).HasColumnName("stock_version");
        map.Property(row => row.PhysicalVersion).HasColumnName("physical_version");
        map.Property(row => row.InspectionNote).HasColumnName("inspection_note").HasMaxLength(1000);
        map.HasOne<StockWriteOffRequest>().WithOne().HasForeignKey<StockWriteOffRequest>(row => row.SupersedesRequestId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<PostIssueWasteRequest> map)
    {
        map.ToTable("post_issue_waste_requests", "ims", table =>
        {
            RequestChecks(table, "post_issue_waste");
            table.HasCheckConstraint("ck_post_issue_waste_basis",
                "job_version >= 0 AND issued_quantity > 0 AND returned_quantity >= 0 AND waste_quantity >= 0 " +
                "AND quantity <= issued_quantity - returned_quantity - waste_quantity AND source_token ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_post_issue_waste_verification", "verification_note !~ '^[[:space:][:punct:]]*$'");
        });
        map.Property(row => row.IssueMovementId).HasColumnName("issue_movement_id");
        map.Property(row => row.JobId).HasColumnName("job_id");
        map.Property(row => row.RequirementId).HasColumnName("requirement_id");
        map.Property(row => row.JobVersion).HasColumnName("job_version");
        map.Property(row => row.SourceToken).HasColumnName("source_token").HasMaxLength(64);
        map.Property(row => row.IssuedQuantity).HasColumnName("issued_quantity").HasColumnType("numeric");
        map.Property(row => row.ReturnedQuantity).HasColumnName("returned_quantity").HasColumnType("numeric");
        map.Property(row => row.WasteQuantity).HasColumnName("waste_quantity").HasColumnType("numeric");
        map.Property(row => row.VerificationNote).HasColumnName("verification_note").HasMaxLength(1000);
        map.HasOne<StockMovement>().WithMany().HasForeignKey(row => row.IssueMovementId).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<Job>().WithMany().HasForeignKey(row => row.JobId).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<JobRequirement>().WithMany().HasForeignKey(row => row.RequirementId).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<PostIssueWasteRequest>().WithOne().HasForeignKey<PostIssueWasteRequest>(row => row.SupersedesRequestId)
            .OnDelete(DeleteBehavior.Restrict);
        map.HasIndex(row => new { row.JobId, row.Status });
    }

    public void Configure(EntityTypeBuilder<StockControlDecision> map)
    {
        map.UseTpcMappingStrategy();
        map.HasKey(row => row.RequestId);
        map.Property(row => row.RequestId).HasColumnName("request_id").ValueGeneratedNever();
        map.Property(row => row.Outcome).HasColumnName("outcome").HasMaxLength(16);
        map.Property(row => row.DecidedBy).HasColumnName("decided_by");
        map.Property(row => row.DecidedAt).HasColumnName("decided_at");
        map.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(1000);
        map.Property(row => row.ReviewTokenDigest).HasColumnName("review_token_digest").HasMaxLength(64);
        map.Property(row => row.OperationReceiptId).HasColumnName("operation_receipt_id");
        map.Property(row => row.ResultingVersion).HasColumnName("resulting_version");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.DecidedBy).OnDelete(DeleteBehavior.Restrict);
        map.HasOne<OperationReceipt>().WithMany().HasForeignKey(row => row.OperationReceiptId).OnDelete(DeleteBehavior.Restrict);
        map.HasIndex(row => row.OperationReceiptId).IsUnique();
    }

    public void Configure(EntityTypeBuilder<StockWriteOffDecision> map)
    {
        map.ToTable("stock_write_off_decisions", "ims", table => DecisionChecks(table, "write_off"));
        map.HasOne<StockWriteOffRequest>().WithOne().HasForeignKey<StockWriteOffDecision>(row => row.RequestId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<PostIssueWasteDecision> map)
    {
        map.ToTable("post_issue_waste_decisions", "ims", table => DecisionChecks(table, "post_issue_waste"));
        map.HasOne<PostIssueWasteRequest>().WithOne().HasForeignKey<PostIssueWasteDecision>(row => row.RequestId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static void RequestChecks<T>(TableBuilder<T> table, string name) where T : StockControlRequest
    {
        table.HasCheckConstraint($"ck_{name}_request_state",
            "(status = 'pending' AND version = 0) OR (status IN ('posted', 'rejected') AND version = 1)");
        table.HasCheckConstraint($"ck_{name}_request_quantity",
            "quantity_precision BETWEEN 0 AND 6 AND quantity > 0 AND quantity <= 999999999999.999999 " +
            "AND scale(quantity) <= quantity_precision");
        table.HasCheckConstraint($"ck_{name}_request_evidence",
            "evidence_kind = 'inspection' AND btrim(evidence_reference) <> '' AND reason !~ '^[[:space:][:punct:]]*$'");
    }

    private static void DecisionChecks<T>(TableBuilder<T> table, string name) where T : StockControlDecision
    {
        table.HasCheckConstraint($"ck_{name}_decision",
            "resulting_version = 1 AND reason !~ '^[[:space:][:punct:]]*$' AND " +
            "((outcome = 'posted' AND review_token_digest IS NOT NULL AND review_token_digest ~ '^[0-9a-f]{64}$') " +
            "OR (outcome = 'rejected' AND review_token_digest IS NULL))");
    }
}
