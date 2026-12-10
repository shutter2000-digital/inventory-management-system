using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Domain.Opening;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Jobs;
using Inventory.Infrastructure.Opening;
using Inventory.Infrastructure.Stock;
using Inventory.Infrastructure.Transactions;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options)
    : IdentityDbContext<InventoryUser, InventoryRole, Guid>(options)
{
    public DbSet<AdminBootstrapRecord> AdminBootstrapRecords => Set<AdminBootstrapRecord>();
    internal DbSet<StaffSessionRecord> StaffSessions => Set<StaffSessionRecord>();
    internal DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    internal DbSet<OperationReceipt> OperationReceipts => Set<OperationReceipt>();
    internal DbSet<Material> Materials => Set<Material>();
    internal DbSet<MaterialCategory> MaterialCategories => Set<MaterialCategory>();
    internal DbSet<UnitOfMeasure> UnitsOfMeasure => Set<UnitOfMeasure>();
    internal DbSet<StockPosition> StockPositions => Set<StockPosition>();
    internal DbSet<Supplier> Suppliers => Set<Supplier>();
    internal DbSet<StockCount> StockCounts => Set<StockCount>();
    internal DbSet<AdjustmentRequest> AdjustmentRequests => Set<AdjustmentRequest>();
    internal DbSet<StockPosting> StockPostings => Set<StockPosting>();
    internal DbSet<StockMovement> StockMovements => Set<StockMovement>();
    internal DbSet<IssueDisposition> IssueDispositions => Set<IssueDisposition>();
    internal DbSet<Job> Jobs => Set<Job>();
    internal DbSet<JobClosureRecord> JobClosures => Set<JobClosureRecord>();
    internal DbSet<JobRequirement> JobRequirements => Set<JobRequirement>();
    internal DbSet<JobRequirementRevision> JobRequirementRevisions => Set<JobRequirementRevision>();
    internal DbSet<JobRequirementRevisionLine> JobRequirementRevisionLines => Set<JobRequirementRevisionLine>();
    internal DbSet<Reservation> Reservations => Set<Reservation>();
    internal DbSet<ReservationEvent> ReservationEvents => Set<ReservationEvent>();
    internal DbSet<OpeningBatch> OpeningBatches => Set<OpeningBatch>();
    internal DbSet<OpeningLine> OpeningLines => Set<OpeningLine>();
    internal DbSet<OpeningEstablishment> OpeningEstablishments => Set<OpeningEstablishment>();
    internal DbSet<InventoryPermission> Permissions => Set<InventoryPermission>();
    internal DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    internal DbSet<StockControlAppointment> StockControlAppointments => Set<StockControlAppointment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("ims");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(InventoryDbContext).Assembly);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SetIdentityTimestamps();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SetIdentityTimestamps();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void SetIdentityTimestamps()
    {
        var now = DateTimeOffset.UtcNow;

        foreach (var entry in ChangeTracker.Entries<InventoryUser>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Modified:
                    entry.Property(user => user.CreatedAt).IsModified = false;
                    entry.Entity.UpdatedAt = now;
                    break;
            }
        }
    }
}
