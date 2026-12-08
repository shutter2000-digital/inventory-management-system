using Inventory.Application.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Inventory.Infrastructure.Identity;

public static class InventoryIdentity
{
    public static IServiceCollection AddInventoryIdentity(this IServiceCollection services, bool enableCredentialTokens = false)
    {
        var identityBuilder = services.AddIdentityCore<InventoryUser>(options =>
        {
            options.Password.RequiredLength = 12;
            options.User.RequireUniqueEmail = false;
        })
            .AddRoles<InventoryRole>()
            .AddEntityFrameworkStores<InventoryDbContext>();

        if (enableCredentialTokens)
        {
            identityBuilder.AddTokenProvider<StaffCredentialTokens>(StaffCredentialTokens.Name);
            services.Configure<IdentityOptions>(options => options.Tokens.PasswordResetTokenProvider = StaffCredentialTokens.Name);
        }

        services.AddOptions<StaffAuthenticationOptions>();
        services.AddOptions<IdentityOptions>().Configure<IOptions<StaffAuthenticationOptions>>((identity, settings) =>
        {
            identity.Lockout.MaxFailedAccessAttempts = settings.Value.MaxFailedAccessAttempts;
            identity.Lockout.DefaultLockoutTimeSpan = settings.Value.LockoutDuration;
        });
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<StaffPasswordTiming>();
        services.AddScoped<StaffAuthentication>();
        services.AddScoped<IStaffAccountReader, StaffAccountReader>();
        services.AddScoped<AdminBootstrap>();
        services.AddSingleton<AccountSignInEligibility>();
        return services;
    }
}
