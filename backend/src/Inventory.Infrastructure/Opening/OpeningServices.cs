using Inventory.Application.Opening;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Opening;

public static class OpeningServices
{
    public static IServiceCollection AddInventoryOpening(this IServiceCollection services)
    {
        services.AddScoped<IOpeningStore, OpeningRepository>();
        services.AddScoped<OpeningCommands>();
        foreach (var action in OpeningCommands.Actions)
        {
            services.AddSingleton(action);
        }
        return services;
    }
}
