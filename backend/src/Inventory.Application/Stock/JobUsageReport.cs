namespace Inventory.Application.Stock;

public sealed record JobUsageQuery(int Offset, int Limit, Guid? JobId, Guid? MaterialId, bool ShortagesOnly);

public sealed class JobUsageRow
{
    public Guid JobId { get; init; }
    public string JobStatus { get; init; } = "";
    public Guid MaterialId { get; init; }
    public string MaterialCode { get; init; } = "";
    public Guid BaseUnitId { get; init; }
    public string Unit { get; init; } = "";
    public decimal? OriginalApproved { get; init; }
    public decimal? CurrentApproved { get; init; }
    public decimal GrossIssued { get; init; }
    public decimal ReusableReturned { get; init; }
    public decimal NetIssued { get; init; }
    public decimal PostIssueWaste { get; init; }
    public decimal ReplacementIssued { get; init; }
    public decimal ReplacementReturned { get; init; }
    public decimal OverrunIssued { get; init; }
    public decimal OverrunReturned { get; init; }
    public decimal Reserved { get; init; }
    public decimal Shortage { get; init; }
}

public interface IJobUsageReportReader
{
    Task<StockPage<JobUsageRow>> ReadAsync(JobUsageQuery query, CancellationToken ct);
}
