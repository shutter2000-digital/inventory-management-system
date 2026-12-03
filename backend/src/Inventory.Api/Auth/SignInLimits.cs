using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Inventory.Api.Contracts;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Inventory.Api.Auth;

internal sealed class SignInLimits : IDisposable
{
    internal const string IpPolicy = "staff-sign-in-ip";
    private readonly PartitionedRateLimiter<string> accountLimiter;

    public SignInLimits(IOptions<SignInLimitOptions> options)
    {
        var settings = options.Value;
        accountLimiter = PartitionedRateLimiter.Create<string, int>(account =>
            RateLimitPartition.GetFixedWindowLimiter(Bucket(account), _ => Settings(settings.AccountSignInLimit, settings.SignInWindow)));
    }

    internal static void AddServices(IServiceCollection services, IConfigurationSection configuration)
    {
        services.AddOptions<SignInLimitOptions>().Bind(configuration)
            .Validate(options => options.IpSignInLimit is >= 1 and <= 1000
                && options.AccountSignInLimit is >= 1 and <= 1000
                && options.SignInWindow >= TimeSpan.FromSeconds(1)
                && options.SignInWindow <= TimeSpan.FromHours(1), "Invalid authentication rate limits.")
            .ValidateOnStart();
        services.AddSingleton<SignInLimits>();
        services.AddRateLimiter(options => options.AddPolicy<int, IpSignInPolicy>(IpPolicy));
    }

    internal RateLimitLease AcquireForAccount(string normalizedUsername) => accountLimiter.AttemptAcquire(normalizedUsername);

    internal static IResult Rejected(HttpContext context, RateLimitLease lease)
    {
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        return ApiProblems.Create(429, ApiErrorCodes.SignInRateLimited, "Too many sign-in attempts. Try again later.");
    }

    // Process-randomized ordinal hashing and a fixed number of partitions bound attacker-controlled memory.
    internal static int Bucket(string key) => StringComparer.Ordinal.GetHashCode(key) & 8191;

    internal static FixedWindowRateLimiterOptions Settings(int limit, TimeSpan window) => new()
    {
        PermitLimit = limit,
        Window = window,
        QueueLimit = 0,
        AutoReplenishment = false
    };

    public void Dispose() => accountLimiter.Dispose();
}

internal sealed class SignInLimitOptions
{
    public int IpSignInLimit { get; set; } = 60;
    public int AccountSignInLimit { get; set; } = 15;
    public TimeSpan SignInWindow { get; set; } = TimeSpan.FromMinutes(1);
}

internal sealed class IpSignInPolicy(IOptions<SignInLimitOptions> options) : IRateLimiterPolicy<int>
{
    public Func<OnRejectedContext, CancellationToken, ValueTask> OnRejected => (context, _) =>
        new(SignInLimits.Rejected(context.HttpContext, context.Lease).ExecuteAsync(context.HttpContext));

    public RateLimitPartition<int> GetPartition(HttpContext context)
    {
        // Connection data only changes through the explicitly configured forwarded-header middleware.
        var address = context.Connection.RemoteIpAddress;
        if (address?.IsIPv4MappedToIPv6 == true)
        {
            address = address.MapToIPv4();
        }

        if (address?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            var prefix = address.GetAddressBytes();
            prefix.AsSpan(8).Clear();
            address = new IPAddress(prefix);
        }

        return RateLimitPartition.GetFixedWindowLimiter(SignInLimits.Bucket(address?.ToString() ?? "unknown"),
            _ => SignInLimits.Settings(options.Value.IpSignInLimit, options.Value.SignInWindow));
    }
}
