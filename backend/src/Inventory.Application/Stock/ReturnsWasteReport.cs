namespace Inventory.Application.Stock;

/// <summary>
/// Kinds reported by the returns and wastage view. Reusable returns and approved in-stock write-offs are physical
/// movements. Approved post-issue waste is a disposition of an earlier issue with no further stock movement.
/// </summary>
public static class ReturnsWasteKinds
{
    public const string ReusableReturn = "reusable_return";
    public const string InStockWaste = "in_stock_waste";
    public const string PostIssueWaste = "post_issue_waste";
    public static readonly string[] All = [ReusableReturn, InStockWaste, PostIssueWaste];
}

public sealed record ReturnsWasteQuery(int Offset, int Limit, bool Descending, Guid? MaterialId, string? Kind,
    DateOnly? From, DateOnly? To);

public sealed class ReturnsWasteRow
{
    public Guid Id { get; init; }
    public string Kind { get; init; } = "";
    public DateOnly EffectiveDate { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public Guid MaterialId { get; init; }
    public string MaterialCode { get; init; } = "";
    public string MaterialName { get; init; } = "";
    public Guid BaseUnitId { get; init; }
    public string Unit { get; init; } = "";
    public decimal Quantity { get; init; }
    public Guid? JobId { get; init; }
    public string? JobReference { get; init; }
    public Guid? IssueMovementId { get; init; }
    public Guid? PostingId { get; init; }
}

/// <summary>Totals for one material in its recorded base unit. Rows in different units are never combined.</summary>
public sealed record ReturnsWasteMaterialTotal(Guid MaterialId, string MaterialCode, Guid BaseUnitId, string Unit,
    decimal ReusableReturned, decimal InStockWaste, decimal PostIssueWaste);

public sealed record ReturnsWastePage(IReadOnlyList<ReturnsWasteRow> Items, int TotalCount,
    IReadOnlyList<ReturnsWasteMaterialTotal> MaterialTotals);

public interface IReturnsWasteReportReader
{
    Task<ReturnsWastePage> ReadAsync(ReturnsWasteQuery query, CancellationToken ct);
}
