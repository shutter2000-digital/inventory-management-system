using Inventory.Application.Audit;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Stock;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Transactions;

public static class TransactionServices
{
    public static IServiceCollection AddInventoryTransactions(this IServiceCollection services) => services
        .AddSingleton<BusinessActions>()
        .AddScoped<PostgreSqlStockLocks>()
        .AddScoped<IStockWriter, PostgreSqlStockWriter>()
        .AddScoped<IStockReader, PostgreSqlStockReader>()
        .AddScoped<IJobUsageReportReader, JobUsageReportReader>()
        .AddScoped<ReceiptCommands>()
        .AddSingleton(ReceiptCommands.Action)
        .AddScoped<IssueCommands>()
        .AddSingleton(IssueCommands.Action)
        .AddScoped<ReturnCommands>()
        .AddSingleton(ReturnCommands.Action)
        .AddScoped<IStockReconciliationStore, StockReconciliationRepository>()
        .AddScoped<StockReconciliationCommands>()
        .AddSingleton(StockReconciliationCommands.RecordAction)
        .AddSingleton(StockReconciliationCommands.RequestAction)
        .AddSingleton(StockReconciliationCommands.ApproveAction)
        .AddSingleton(StockReconciliationCommands.RejectAction)
        .AddScoped<IBusinessOperations, PostgreSqlBusinessOperations>()
        .AddScoped<IOperationRecovery, PostgreSqlOperationRecovery>()
        .AddScoped<IAuditReader, AuditReader>();
}
