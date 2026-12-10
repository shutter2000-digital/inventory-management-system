using Inventory.Application.Authorization;

namespace Inventory.Application.Transactions;

public sealed record BusinessFailure(int Status, string Code, string Title, string? Field = null)
{
    public static BusinessFailure NotFound { get; } = new(404, "resource.notFound", "Resource not found.");
    public static BusinessFailure StaleVersion { get; } = new(409, "resource.staleVersion", "The resource changed. Refresh it before editing.");
    public static BusinessFailure Unavailable { get; } = new(503, "server.unavailable", "The service is unavailable.");

    public static BusinessFailure Invalid(string field, string title, string code = "validation.failed") =>
        new(422, code, title, field);

    public static BusinessFailure Denied(AccessDecision decision) => decision switch
    {
        AccessDecision.Unauthenticated => new(401, "auth.required", "Sign in to continue."),
        AccessDecision.PasswordChangeRequired => new(403, "auth.passwordChangeRequired", "Change your password to continue."),
        AccessDecision.SelfApproval => new(403, "approval.selfApproval", "A different authorized staff member must decide this request."),
        AccessDecision.ResourceHidden => NotFound,
        _ => new(403, "auth.forbidden", "Access denied.")
    };
}

public sealed record OperationReference(string Type, Guid Id);

public sealed record BusinessAudit(string TargetType, Guid TargetId, object? Before, object After, string? Reason = null,
    IReadOnlyList<OperationReference>? RelatedReferences = null, string? ApprovalReference = null, string? ApproverUsername = null);

public sealed record BusinessOutcome<T>(int Status, string? Location, T Body, Guid TargetId);

public sealed record BusinessResult<T>(BusinessOutcome<T>? Outcome, BusinessFailure? Failure, BusinessAudit? Audit,
    bool Replayed = false, bool RecomputeResources = false, DateTimeOffset? CommittedAt = null)
{
    public static BusinessResult<T> Reject(BusinessFailure error) => new(null, error, null);

    public static BusinessResult<T> Change(T body, BusinessAudit audit, string? location = null) =>
        new(new BusinessOutcome<T>(location is null ? 200 : 201, location, body, audit.TargetId), null, audit);

    public static BusinessResult<T> ResourcesChanged() => new(null, null, null, RecomputeResources: true);
}

public sealed record BusinessOperation(Guid Key, string Action, Guid? TargetId = null);

public sealed record BusinessTransaction(Guid ReceiptId, StaffActor Actor, DateTimeOffset RecordedAt);

public interface IBusinessOperations
{
    Task<BusinessResult<T>> ExecuteAsync<T>(BusinessOperation operation, object normalizedPayload,
        Func<BusinessTransaction, CancellationToken, Task<BusinessResult<T>>> apply,
        CancellationToken cancellationToken);
}

public sealed record CommittedOperation(Guid OperationId, string Operation, DateTimeOffset CommittedAt,
    IReadOnlyList<OperationReference> ResultReferences);

public interface IOperationRecovery
{
    Task<CommittedOperation?> FindAsync(Guid clientOperationId, CancellationToken cancellationToken);
}
