using Inventory.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Jobs;

public static class JobServices
{
    public static IServiceCollection AddInventoryJobs(this IServiceCollection services) => services
        .AddScoped<IJobStore, JobRepository>()
        .AddScoped<IJobReservationStore, JobReservationRepository>()
        .AddScoped<IJobReadinessStore, JobReadinessRepository>()
        .AddScoped<JobCommands>()
        .AddScoped<JobReservationCommands>()
        .AddScoped<JobActivationCommands>()
        .AddScoped<JobReadiness>()
        .AddScoped<JobClosureCommands>()
        .AddScoped<IExceptionalClosureStore, ExceptionalClosureStore>()
        .AddScoped<ExceptionalJobClosures>()
        .AddSingleton(JobWasteReplacements.CreateOverrunAction)
        .AddSingleton(JobWasteReplacements.ApproveOverrunAction)
        .AddSingleton(JobWasteReplacements.RejectOverrunAction)
        .AddSingleton(ExceptionalJobClosures.CreateAction)
        .AddSingleton(ExceptionalJobClosures.ApproveAction)
        .AddSingleton(ExceptionalJobClosures.RejectAction)
        .AddScoped<IJobReductionStore, JobReductionStore>()
        .AddScoped<JobRequirementReductions>()
        .AddScoped<IJobWasteReplacementStore, JobWasteReplacementStore>()
        .AddScoped<JobWasteReplacements>()
        .AddSingleton(JobWasteReplacements.CreateAction)
        .AddSingleton(JobWasteReplacements.ApproveAction)
        .AddSingleton(JobWasteReplacements.RejectAction)
        .AddSingleton(JobRequirementReductions.CreateAction)
        .AddSingleton(JobRequirementReductions.ApproveAction)
        .AddSingleton(JobRequirementReductions.RejectAction)
        .AddSingleton(JobCommands.CreateAction)
        .AddSingleton(JobCommands.SetRequirementAction)
        .AddSingleton(JobReservationCommands.ReserveAction)
        .AddSingleton(JobReservationCommands.ReleaseAction)
        .AddSingleton(JobReservationCommands.ReallocateAction)
        .AddSingleton(JobActivationCommands.Action)
        .AddSingleton(JobClosureCommands.CompleteAction)
        .AddSingleton(JobClosureCommands.CancelAction);
}
