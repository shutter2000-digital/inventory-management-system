using System.Text.Json;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;

namespace Inventory.Infrastructure.Stock;

/// <summary>
/// Records each report export as a security-scope audit event (proposed, ADR 032). Business-scope events must reference
/// an operation receipt, and an export changes nothing, so the access record uses the security scope. The event holds
/// the report key, the applied filter names and values, and the row count, never report data.
/// </summary>
public sealed class ReportExportAudit(InventoryDbContext context, TimeProvider clock)
{
    public const string Action = "report.exported";

    /// <summary>Throws if the event cannot be stored, so callers can refuse an unaudited export.</summary>
    public async Task RecordAsync(Guid actorId, string reportKey, IReadOnlyDictionary<string, string> filters, int rows,
        CancellationToken cancellationToken)
    {
        context.AuditEvents.Add(new AuditEvent
        {
            ActorId = actorId,
            Action = Action,
            TargetType = "report",
            TargetId = reportKey,
            RecordedAt = clock.GetUtcNow(),
            CorrelationId = AuthorizationDenialAudit.CurrentCorrelationId(),
            AfterData = JsonSerializer.Serialize(new { rows, filters })
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }
}
