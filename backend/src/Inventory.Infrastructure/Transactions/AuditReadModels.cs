using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Transactions;

/// <summary>Read-only row from a scope-filtered audit view. The runtime role can SELECT only these views, not the table.</summary>
internal abstract class AuditViewRow
{
    public Guid Id { get; init; }
    public Guid? ActorId { get; init; }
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

internal sealed class BusinessAuditRow : AuditViewRow;

internal sealed class SecurityAuditRow : AuditViewRow;

internal sealed class AuditViewConfiguration : IEntityTypeConfiguration<BusinessAuditRow>, IEntityTypeConfiguration<SecurityAuditRow>
{
    public void Configure(EntityTypeBuilder<BusinessAuditRow> builder) => Map(builder, "business_audit_events");

    public void Configure(EntityTypeBuilder<SecurityAuditRow> builder) => Map(builder, "security_audit_events");

    private static void Map<T>(EntityTypeBuilder<T> builder, string view) where T : AuditViewRow
    {
        builder.HasNoKey().ToView(view, "control");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.ActorId).HasColumnName("actor_id");
        builder.Property(row => row.Action).HasColumnName("action");
        builder.Property(row => row.TargetType).HasColumnName("target_type");
        builder.Property(row => row.TargetId).HasColumnName("target_id");
        builder.Property(row => row.RecordedAt).HasColumnName("recorded_at");
        builder.Property(row => row.Reason).HasColumnName("reason");
        builder.Property(row => row.CorrelationId).HasColumnName("correlation_id");
        builder.Property(row => row.BeforeData).HasColumnName("before_data").HasColumnType("jsonb");
        builder.Property(row => row.AfterData).HasColumnName("after_data").HasColumnType("jsonb");
        builder.Property(row => row.RelatedRefs).HasColumnName("related_refs").HasColumnType("jsonb");
    }
}
