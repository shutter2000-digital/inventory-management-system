using Inventory.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Jobs;

public static class JobServices
{
    public static IServiceCollection AddInventoryJobs(this IServiceCollection services) => services
        .AddScoped<IJobStore, JobRepository>()
        .AddScoped<IJobReservationStore, JobReservationRepository>()
        .AddScoped<JobCommands>()
        .AddScoped<JobReservationCommands>()
        .AddSingleton(JobCommands.CreateAction)
        .AddSingleton(JobCommands.SetRequirementAction)
        .AddSingleton(JobReservationCommands.ReserveAction)
        .AddSingleton(JobReservationCommands.ReleaseAction)
        .AddSingleton(JobReservationCommands.ReallocateAction);
    // JobActivationCandidate and its BusinessAction remain intentionally unregistered pending Q-05 review.
}
