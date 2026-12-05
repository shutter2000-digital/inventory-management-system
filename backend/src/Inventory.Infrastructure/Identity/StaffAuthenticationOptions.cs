namespace Inventory.Infrastructure.Identity;

public sealed class StaffAuthenticationOptions
{
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(30);
    public TimeSpan AbsoluteLifetime { get; set; } = TimeSpan.FromHours(12);
    public TimeSpan LastSeenInterval { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);
    public int MaxFailedAccessAttempts { get; set; } = 5;
}
