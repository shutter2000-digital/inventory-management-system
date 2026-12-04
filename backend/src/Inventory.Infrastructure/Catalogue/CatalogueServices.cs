using Inventory.Application.Catalogue;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Catalogue;

public static class CatalogueServices
{
    public static IServiceCollection AddInventoryCatalogue(this IServiceCollection services)
    {
        services.AddScoped<CatalogueRepository>();
        services.AddScoped<ICatalogueReader>(provider => provider.GetRequiredService<CatalogueRepository>());
        services.AddScoped<ICatalogueWriter>(provider => provider.GetRequiredService<CatalogueRepository>());
        services.AddScoped<IBusinessOperations, PostgreSqlBusinessOperations>();
        services.AddScoped<CatalogueCommands>();
        return services;
    }
}
