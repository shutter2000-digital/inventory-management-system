using Inventory.Application.Catalogue;
using Inventory.Application.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Catalogue;

public static class CatalogueServices
{
    public static IServiceCollection AddInventoryCatalogue(this IServiceCollection services)
    {
        services.AddScoped<CatalogueRepository>();
        services.AddScoped<ICatalogueReader>(provider => provider.GetRequiredService<CatalogueRepository>());
        services.AddScoped<ICatalogueWriter>(provider => provider.GetRequiredService<CatalogueRepository>());
        services.AddScoped<ISupplierCatalogue>(provider => provider.GetRequiredService<CatalogueRepository>());
        foreach (var action in BusinessActions.Catalogue)
        {
            services.AddSingleton(action);
        }
        services.AddScoped<CatalogueCommands>();
        services.AddScoped<SupplierCommands>();
        return services;
    }
}
