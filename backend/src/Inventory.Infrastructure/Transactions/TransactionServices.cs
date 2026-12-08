using Inventory.Application.Audit;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Stock;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Transactions;

public static class TransactionServices
{
    public static IServiceCollection AddInventoryTransactions(this IServiceCollection services) => services
        .AddSingleton<BusinessActions>()
        .AddScoped<StaffAccountCommands>()
        .AddSingleton(StaffAccountCommands.Create)
        .AddSingleton(StaffAccountCommands.Status)
        .AddSingleton(StaffAccountCommands.DemoRoles)
        .AddScoped<DemoRoleApprovals>()
        .AddScoped<PostgreSqlStockLocks>()
        .AddScoped<IStockWriter, PostgreSqlStockWriter>()
        .AddScoped<IStockReader, PostgreSqlStockReader>()
        .AddScoped<IJobUsageReportReader, JobUsageReportReader>()
        .AddScoped<IReturnsWasteReportReader, ReturnsWasteReportReader>()
        .AddScoped<ReportExportAudit>()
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
        .AddScoped<IReceiptCorrectionStore, ReceiptCorrectionStore>()
        .AddScoped<ReceiptCorrections>()
        .AddSingleton(ReceiptCorrections.Create)
        .AddSingleton(ReceiptCorrections.Approve)
        .AddSingleton(ReceiptCorrections.Reject)
        .AddScoped<IStockControlStore, StockControlRepository>()
        .AddScoped<StockControlReads>()
        .AddScoped<StockControlCommands>()
        .AddSingleton(StockControlAccess.WriteOffSubmit)
        .AddSingleton(StockControlAccess.WriteOffApprove)
        .AddSingleton(StockControlAccess.WriteOffReject)
        .AddSingleton(StockControlAccess.WasteSubmit)
        .AddSingleton(StockControlAccess.WasteApprove)
        .AddSingleton(StockControlAccess.WasteReject)
        .AddScoped<IBusinessOperations, PostgreSqlBusinessOperations>()
        .AddScoped<IOperationRecovery, PostgreSqlOperationRecovery>()
        .AddScoped<IAuditReader, AuditReader>();
}
