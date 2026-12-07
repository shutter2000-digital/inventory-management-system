using System.Net;
using System.Security.Cryptography.X509Certificates;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Inventory.Api.Auth;

internal static class AuthConfiguration
{
    internal const string Scheme = "IMS.Staff";
    internal const string CsrfHeader = "X-CSRF-Token";

    internal static bool AllowsPendingPasswordChange(PathString path, bool hasAllowance) =>
        !path.StartsWithSegments("/api") || hasAllowance;

    internal static void AddStaffAuthentication(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration.GetSection("Authentication");
        var profile = AuthCookieProfile.ForEnvironment(builder.Environment);
        services.AddSingleton(profile);
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<StaffAuthenticationOptions>().Bind(configuration)
            .Validate(options => options.IdleTimeout >= TimeSpan.FromSeconds(10)
                && options.IdleTimeout <= TimeSpan.FromHours(24)
                && options.AbsoluteLifetime >= options.IdleTimeout
                && options.AbsoluteLifetime <= TimeSpan.FromDays(7)
                && options.LastSeenInterval >= TimeSpan.FromSeconds(1)
                && options.LastSeenInterval < options.IdleTimeout
                && options.MaxFailedAccessAttempts is >= 1 and <= 20
                && options.LockoutDuration >= TimeSpan.FromSeconds(10)
                && options.LockoutDuration <= TimeSpan.FromHours(24), "Invalid authentication session or lockout settings.")
            .ValidateOnStart();
        // Email recovery stays off unless enabled; an enabled but incomplete configuration fails at startup.
        services.AddOptions<StaffRecoveryOptions>().Bind(builder.Configuration.GetSection(StaffRecoveryOptions.Section))
            .Validate(options => !options.Enabled || options.IsConfigured, "Invalid Identity:Recovery email settings.")
            .ValidateOnStart();

        services.AddSingleton<AuthKeyRing>();
        services.AddSingleton<IDataProtectionProvider>(provider =>
        {
            var keys = provider.GetRequiredService<AuthKeyRing>();
            return DataProtectionProvider.Create(keys.Directory, protection =>
            {
                protection.SetApplicationName("Shutter2000.IMS." + profile.KeyRingName);
                if (keys.Certificate is not null)
                {
                    protection.ProtectKeysWithCertificate(keys.Certificate);
                }
            });
        });

        services.AddScoped<StaffCookieEvents>();
        services.AddAuthentication(Scheme).AddCookie(Scheme, options =>
        {
            profile.Configure(options.Cookie, profile.SessionCookie);
            options.SlidingExpiration = false;
            options.EventsType = typeof(StaffCookieEvents);
        });
        services.AddOptions<CookieAuthenticationOptions>(Scheme)
            .Configure<TimeProvider>((options, clock) => options.TimeProvider = clock);
        services.AddStaffAuthorization();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = CsrfHeader;
            profile.Configure(options.Cookie, profile.CsrfCookie);
        });
        SignInLimits.AddServices(services, configuration);
    }

    internal static void UseStaffAuthentication(this WebApplication app)
    {
        // Check deployment configuration before the server starts accepting requests.
        _ = app.Services.GetRequiredService<AuthKeyRing>();
        var cookieProfile = app.Services.GetRequiredService<AuthCookieProfile>();
        if (app.Configuration.GetValue<bool>("ForwardedHeaders_Enabled")
            || app.Configuration.GetValue<bool>("ASPNETCORE_FORWARDEDHEADERS_ENABLED"))
        {
            throw new InvalidOperationException("Configure Authentication:TrustedProxyAddress instead of enabling automatic forwarded headers.");
        }
        var proxy = app.Configuration["Authentication:TrustedProxyAddress"];
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            if (!IPAddress.TryParse(proxy, out var address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            {
                throw new InvalidOperationException("Authentication:TrustedProxyAddress must be one known proxy IP address.");
            }

            var options = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1
            };
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.KnownProxies.Add(address);
            app.UseForwardedHeaders(options);
        }

        app.UseRouting();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api/v1/auth"))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!cookieProfile.Allows(context.Request))
                {
                    await ApiProblems.Create(400, ApiErrorCodes.HttpsRequired, "Authentication requires HTTPS.").ExecuteAsync(context);
                    return;
                }
            }

            await next(context);
        });
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.User.Identity?.IsAuthenticated == true)
            {
                context.Response.Headers.CacheControl = "no-store";
                if (context.Features.Get<StaffRequestSession>()?.Account.MustChangePassword == true
                    && !AllowsPendingPasswordChange(context.Request.Path,
                        context.GetEndpoint()?.Metadata.GetMetadata<AllowInitialPasswordChange>() is not null))
                {
                    await AuthorizationProblems.Denied(AccessDecision.PasswordChangeRequired)
                        .ExecuteAsync(context);
                    return;
                }
            }

            await next(context);
        });
        app.UseRateLimiter();
        app.UseStaffAuthorization();
    }
}

internal sealed record AuthCookieProfile(string SessionCookie, string CsrfCookie, string KeyRingName, bool LocalHttp)
{
    internal static AuthCookieProfile ForEnvironment(IHostEnvironment environment)
    {
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return new("ims-dev-session", "ims-dev-csrf", environment.IsDevelopment() ? "Development" : "Testing", true);
        }

        return environment.IsEnvironment("LocalDevelopment")
            ? new("ims-local-session", "ims-local-csrf", "LocalDevelopment", true)
            : new("__Host-ims-session", "__Host-ims-csrf", "Production", false);
    }

    internal bool Allows(HttpRequest request) => request.IsHttps || (LocalHttp
        && (string.Equals(request.Host.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(request.Host.Host?.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address))));

    internal void Configure(CookieBuilder cookie, string name)
    {
        cookie.Name = name;
        cookie.Path = "/";
        cookie.HttpOnly = true;
        cookie.SameSite = SameSiteMode.Lax;
        cookie.SecurePolicy = LocalHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        cookie.IsEssential = true;
    }
}

internal sealed class AuthKeyRing : IDisposable
{
    public AuthKeyRing(IConfiguration configuration, AuthCookieProfile profile)
    {
        var directory = configuration["Authentication:DataProtectionKeyPath"];
        if (profile.LocalHttp && string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Shutter2000", "IMS", profile.KeyRingName);
        }

        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException("Set Authentication:DataProtectionKeyPath to an absolute private directory.");
        }

        if (!profile.LocalHttp)
        {
            var certificatePath = configuration["Authentication:DataProtectionCertificatePath"];
            if (string.IsNullOrWhiteSpace(certificatePath) || !Path.IsPathFullyQualified(certificatePath))
            {
                throw new InvalidOperationException("Configure an absolute production Data Protection certificate path.");
            }

            Certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath,
                configuration["Authentication:DataProtectionCertificatePassword"], X509KeyStorageFlags.EphemeralKeySet);
            using var privateKey = Certificate.GetRSAPrivateKey();
            if (privateKey is null)
            {
                Certificate.Dispose();
                throw new InvalidOperationException("The Data Protection certificate requires an RSA private key.");
            }
        }

        try
        {
            Directory = OperatingSystem.IsWindows() ? System.IO.Directory.CreateDirectory(directory)
                : System.IO.Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch
        {
            Certificate?.Dispose();
            throw;
        }
    }

    internal DirectoryInfo Directory { get; }
    internal X509Certificate2? Certificate { get; }

    public void Dispose() => Certificate?.Dispose();
}
