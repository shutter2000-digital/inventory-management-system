using Inventory.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Identity;

public static class InventoryIdentity
{
    public static IServiceCollection AddInventoryIdentity(this IServiceCollection services)
    {
        services.AddIdentityCore<InventoryUser>(options =>
        {
            options.Password.RequiredLength = 12;
            options.User.RequireUniqueEmail = false;
        })
            .AddRoles<InventoryRole>()
            .AddEntityFrameworkStores<InventoryDbContext>();

        services.AddScoped<AdminBootstrap>();
        services.AddSingleton<AccountSignInEligibility>();
        return services;
    }
}
