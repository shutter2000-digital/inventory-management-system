using System.Diagnostics;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Inventory.Infrastructure.Identity;

public sealed class AuthorizationDenialAudit(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<AuthorizationDenialAudit> logger) : IAuthorizationDenialAudit
{
    private const int EventsPerMinute = 60;
    private readonly bool[] usedBuckets = new bool[512];
    private long window = long.MinValue;
    private int budget;

    public async Task RecordAsync(Guid actorId, AccessDecision decision, string? permission, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || decision is AccessDecision.Allowed or AccessDecision.Unauthenticated)
        {
            return;
        }

        var knownPermission = PermissionCatalogue.IsKnown(permission) ? permission : null;
        var now = clock.GetUtcNow();
        if (!ReserveEvent(actorId, decision, knownPermission, now))
        {
            return;
        }

        try
        {
            // A denied mutation's transaction must never be committed for its audit event.
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            context.AuditEvents.Add(new AuditEvent
            {
                ActorId = actorId,
                Action = "authorization.denied",
                TargetType = knownPermission is null ? "protected_endpoint" : "permission",
                TargetId = knownPermission,
                Reason = decision.ToString(),
                RecordedAt = now,
                CorrelationId = CurrentCorrelationId()
            });
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error) when (error is DbUpdateException or NpgsqlException or TimeoutException)
        {
            logger.LogWarning("Could not persist a security authorization denial event.");
        }
    }

    internal static Guid? CurrentCorrelationId() =>
        Activity.Current is { } activity && Guid.TryParseExact(activity.TraceId.ToHexString(), "N", out var id)
            && id != Guid.Empty ? id : null;

    private bool ReserveEvent(Guid actorId, AccessDecision decision, string? permission, DateTimeOffset now)
    {
        var minute = now.ToUnixTimeSeconds() / 60;
        var bucket = HashCode.Combine(actorId, decision, permission) & (usedBuckets.Length - 1);
        lock (usedBuckets)
        {
            if (minute > window)
            {
                window = minute;
                budget = EventsPerMinute;
                Array.Clear(usedBuckets);
            }

            if (budget == 0 || usedBuckets[bucket])
            {
                return false;
            }

            usedBuckets[bucket] = true;
            budget--;
            return true;
        }
    }
}
