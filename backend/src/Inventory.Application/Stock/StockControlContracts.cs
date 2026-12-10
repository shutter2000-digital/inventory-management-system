using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed record StockControlEvidence(string Kind, string Reference);
public sealed record WriteOffInput(Guid MaterialId, decimal Quantity, long ExpectedStockVersion,
    long ExpectedPhysicalVersion, string InspectionNote, string Reason, StockControlEvidence Evidence, Guid? SupersedesRequestId);
public sealed record PostIssueWasteInput(Guid IssueMovementId, decimal Quantity, string ExpectedSourceToken,
    long ExpectedJobVersion, string VerificationNote, string Reason, StockControlEvidence Evidence, Guid? SupersedesRequestId);
public sealed record StockControlDecisionInput(long ExpectedVersion, string? ReviewToken, string Reason);
public sealed record StockControlPageQuery(int Offset, int Limit, bool Review, Guid? MaterialId, string? Status,
    DateTimeOffset? From, DateTimeOffset? Until);

public sealed record StockControlMaterial(Guid Id, string Code, string Name, Guid BaseUnitId, string Unit, short Precision);
public sealed record StockControlJob(Guid Id, string Reference);
public sealed record StockControlSummary(Guid Id, string Family, string Status, long Version, StockActor RequestedBy,
    DateTimeOffset RequestedAt, decimal Quantity, StockControlMaterial Material, StockControlJob? Job,
    DateTimeOffset? DecidedAt);

public sealed record StockControlDecisionView(string Outcome, StockActor DecidedBy, DateTimeOffset DecidedAt,
    string Reason, Guid OperationId, long ResultingVersion);

public sealed record WriteOffBasis(decimal OnHand, decimal Reserved, long StockVersion, long PhysicalVersion, string InspectionNote)
{
    public decimal Available => OnHand - Reserved;
}

public sealed record PostIssueWasteBasis(Guid IssueMovementId, Guid RequirementId, long JobVersion,
    IssueDispositionCapacity Capacity, string VerificationNote);

public sealed record WriteOffEffect(Guid PostingId, Guid MovementId, DateOnly EffectiveDate, decimal QuantityDelta,
    decimal OnHand, decimal Reserved, long StockVersion, long PhysicalVersion)
{
    public decimal Available => OnHand - Reserved;
}

public sealed record PostIssueWasteEffect(Guid DispositionId, DateOnly EffectiveDate, decimal Quantity,
    IssueDispositionCapacity Capacity);

public sealed record StockControlDetail<TBasis, TEffect>(StockControlSummary Summary, string Reason,
    StockControlEvidence Evidence, Guid? SupersedesRequestId, TBasis ReviewedBasis, string? ReviewToken,
    string? ApprovalBlocker, StockControlDecisionView? Decision, TEffect? Effect,
    IReadOnlyList<OperationReference> ResultReferences);

public sealed record PostIssueWasteSourceContext(OriginalIssueView Issue, StockControlMaterial Material, StockControlJob Job,
    long JobVersion, IssueDispositionCapacity Capacity, string SourceToken, bool Eligible, string? Blocker);

public sealed record StockControlReadRow<TRequest, TEffect>(TRequest Request, StockControlSummary Summary,
    StockControlDecisionView? Decision, TEffect? Effect, StockBalanceView? Balance = null,
    PostIssueWasteSourceContext? Source = null)
    where TRequest : StockControlRequest;

public interface IStockControlStore
{
    Task<StockPage<StockControlSummary>> ListAsync(bool waste, Guid? requester, StockControlPageQuery query, CancellationToken ct);
    Task<StockControlReadRow<StockWriteOffRequest, WriteOffEffect>?> ReadWriteOffAsync(Guid id, Guid? requester, CancellationToken ct);
    Task<StockControlReadRow<PostIssueWasteRequest, PostIssueWasteEffect>?> ReadWasteAsync(Guid id, Guid? requester, CancellationToken ct);
    Task<StockWriteOffRequest?> FindWriteOffAsync(Guid id, CancellationToken ct);
    Task<PostIssueWasteRequest?> FindWasteAsync(Guid id, CancellationToken ct);
    Task<StockWriteOffRequest?> LockWriteOffAsync(Guid id, CancellationToken ct);
    Task<PostIssueWasteRequest?> LockWasteAsync(Guid id, CancellationToken ct);
    Task<StockControlMaterial?> FindMaterialAsync(Guid materialId, short precision, CancellationToken ct);
    Task<StockActor> FindActorAsync(Guid id, CancellationToken ct);
    Task<PostIssueWasteSourceContext?> ReadSourceAsync(Guid issueMovementId, CancellationToken ct);
    Task<bool> CanSupersedeAsync(bool waste, Guid previousId, Guid requester, Guid targetId, CancellationToken ct);
    Task<bool> HasVerifiedOpeningAsync(Guid materialId, CancellationToken ct);
    void Add(StockWriteOffRequest request);
    void Add(PostIssueWasteRequest request);
    void Add(StockWriteOffDecision decision);
    void Add(PostIssueWasteDecision decision);
}

public static class StockControlAccess
{
    public const string WriteOffTarget = "write_off_request";
    public const string WasteTarget = "post_issue_waste_request";
    public const string CreateWriteOff = "CreateInStockWriteOffRequest";
    public const string ApproveWriteOff = "ApproveInStockWriteOffRequest";
    public const string RejectWriteOff = "RejectInStockWriteOffRequest";
    public const string CreateWaste = "CreatePostIssueWasteRequest";
    public const string ApproveWaste = "ApprovePostIssueWasteRequest";
    public const string RejectWaste = "RejectPostIssueWasteRequest";

    public static BusinessAction WriteOffSubmit { get; } =
        new(CreateWriteOff, PermissionKeys.StockWriteOffRequest, WriteOffTarget, BusinessResponseScope.StockReceipt);
    public static BusinessAction WasteSubmit { get; } =
        new(CreateWaste, PermissionKeys.StockPostIssueWasteRequest, WasteTarget, BusinessResponseScope.StockReceipt,
            [PermissionKeys.JobsRead]);
    public static BusinessAction WriteOffApprove { get; } = WriteOffDecision(ApproveWriteOff);
    public static BusinessAction WriteOffReject { get; } = WriteOffDecision(RejectWriteOff);
    public static BusinessAction WasteApprove { get; } = WasteDecision(ApproveWaste);
    public static BusinessAction WasteReject { get; } = WasteDecision(RejectWaste);

    public static BusinessAction Submit(bool waste) => waste ? WasteSubmit : WriteOffSubmit;
    public static BusinessAction Review(bool waste) => waste ? WasteApprove : WriteOffApprove;

    public static bool HasStandardStock(StaffActor? actor) =>
        InventoryReadVisibility.StockBalances(actor) == InventoryReadScope.Standard && InventoryReadVisibility.StockHistory(actor);

    private static BusinessAction WriteOffDecision(string name) =>
        new(name, PermissionKeys.StockWastePost, WriteOffTarget, BusinessResponseScope.StockReceipt, [PermissionKeys.DirectorDecide]);

    private static BusinessAction WasteDecision(string name) =>
        new(name, PermissionKeys.StockWastePost, WasteTarget, BusinessResponseScope.StockReceipt,
            [PermissionKeys.DirectorDecide, PermissionKeys.JobsRead]);
}
