using Inventory.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Jobs;

public static class JobServices
{
    public static IServiceCollection AddInventoryJobs(this IServiceCollection services) => services
        .AddScoped<IJobStore, JobRepository>()
        .AddScoped<JobCommands>()
        .AddSingleton(JobCommands.CreateAction)
        .AddSingleton(JobCommands.SetRequirementAction);
}
