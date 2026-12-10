using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class ExceptionalJobClosureEndpoints
{
    internal static void MapExceptionalJobClosures(this RouteGroupBuilder jobs)
    {
        var group = jobs.MapGroup("/{id}/exceptional-closure-requests");
        group.MapGet("/basis", BasisAsync).WithName("GetExceptionalJobClosureBasis")
            .RequirePermissions(PermissionKeys.JobsRead)
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<ExceptionalClosureBasisDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((op, _, _) => Describe(op));
        group.MapGet("/{requestId}", DetailAsync).WithName("GetExceptionalJobClosure")
            .RequirePermissions(PermissionKeys.JobsRead)
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<ExceptionalClosureRequestDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((op, _, _) => Describe(op, true));

        Mutation<CreateExceptionalClosureRequest, ExceptionalClosureRequestDto>(group, "", ExceptionalJobClosures.CreateAction,
            async (http, commands, job, _, key, body, ct) =>
                BusinessMutationTransport.Write(http, await commands.CreateAsync(job, key, body.Variant, body.ReviewToken,
                    body.Lines?.Select(line => line?.ToDomain()!).ToArray(), body.Reason,

                    body.Confirmation?.ToDomain(), ct), ExceptionalClosureRequestDto.From), 201);
        Mutation<ApproveJobReductionRequest, JobClosureResultDto>(group, "/{requestId}/approve", ExceptionalJobClosures.ApproveAction,
            async (http, commands, job, request, key, body, ct) =>
            {
                var result = await commands.ApproveAsync(job, request, key, body.ReviewToken, body.Reason, ct);
                return BusinessMutationTransport.Write(http, result, value => JobClosureResultDto.From(value, key, result.CommittedAt!.Value));
            });
        Mutation<RejectJobReductionRequest, ExceptionalClosureRequestDto>(group, "/{requestId}/reject", ExceptionalJobClosures.RejectAction,
            async (http, commands, job, request, key, body, ct) =>
                BusinessMutationTransport.Write(http, await commands.RejectAsync(job, request, key, body.Reason, ct),
                    ExceptionalClosureRequestDto.From));
    }

    private static void Mutation<TBody, TResponse>(RouteGroupBuilder group, string path, BusinessAction action,
        Func<HttpContext, ExceptionalJobClosures, Guid, Guid, Guid, TBody, CancellationToken, Task<IResult>> execute,
        int status = 200) where TBody : class
    {
        group.MapPost(path, async (HttpContext http, ExceptionalJobClosures commands, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0)
                return ApiProblems.InvalidRequest(new ApiFieldError("query", ApiErrorCodes.InvalidRequest, "This endpoint does not accept query parameters."));
            var requestId = Guid.Empty;
            if (path.Length > 0 && !BusinessMutationTransport.TryUuid(http.Request.RouteValues["requestId"] as string, out requestId))
                return BusinessMutationTransport.InvalidId();
            var (job, key, body, failure) = await BusinessMutationTransport.ReadAsync<TBody>(http, false, 262_144, "exceptional closure", ct);
            return failure ?? await execute(http, commands, job, requestId, key, body!, ct);
        }).WithName(action.Name).RequirePermissions([action.Permission, .. action.AdditionalPermissions!])
            .WithMetadata(new IdempotentOperationContract()).Accepts<TBody>("application/json")
            .Produces<TResponse>(status).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((op, _, _) => Describe(op, path.Length > 0));
    }

    private static async Task<IResult> BasisAsync(string id, ExceptionalJobClosures commands, CancellationToken ct)
    {
        if (Denied(commands) is { } denied) return denied;
        if (!BusinessMutationTransport.TryUuid(id, out var job)) return BusinessMutationTransport.InvalidId();
        return await commands.ReadBasisAsync(job, ct) is { } row
            ? Results.Ok(ExceptionalClosureBasisDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> DetailAsync(string id, string requestId, ExceptionalJobClosures commands, CancellationToken ct)
    {
        if (Denied(commands) is { } denied) return denied;
        if (!BusinessMutationTransport.TryUuid(id, out var job) || !BusinessMutationTransport.TryUuid(requestId, out var request))
            return BusinessMutationTransport.InvalidId();
        return await commands.ReadAsync(job, request, ct) is { } row
            ? Results.Ok(ExceptionalClosureRequestDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static IResult? Denied(ExceptionalJobClosures commands)
    {
        if (commands.ReadAccess == AccessDecision.Allowed) return null;
        var failure = BusinessFailure.Denied(commands.ReadAccess);
        return ApiProblems.Create(failure.Status, failure.Code, failure.Title);
    }

    private static Task Describe(OpenApiOperation operation, bool request = false)
    {
        var uuid = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
        JobEndpoints.DescribePath(operation, "id", uuid);
        if (request) JobEndpoints.DescribePath(operation, "requestId", uuid);
        return Task.CompletedTask;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateExceptionalClosureRequest([property: JsonRequired] string Variant,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ReviewToken,
    [property: JsonRequired] ExceptionalClosureLineDto[] Lines, [property: JsonRequired] string Reason,
    ExceptionalClosureConfirmationDto? Confirmation = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ExceptionalClosureConfirmationDto([property: JsonRequired] bool InstallationConfirmed,
    [property: JsonRequired] bool CustomerHandoverConfirmed, [property: JsonRequired] bool MaterialReconciliationConfirmed,
    [property: JsonRequired] string SupervisorConfirmation, string? ExternalHandoverReference = null)
{
    internal JobHandoverConfirmation ToDomain() => new(InstallationConfirmed, CustomerHandoverConfirmed,
        MaterialReconciliationConfirmed, SupervisorConfirmation, ExternalHandoverReference);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ExceptionalClosureLineDto([property: JsonRequired] Guid RequirementId,
    [property: JsonRequired, RegularExpression(ExceptionalClosureLineDto.QuantityPattern)] string AccountedQuantity, [property: JsonRequired] string EvidenceReference,
    string? ShortfallReason = null, string? RetentionReason = null)
{
    internal const string QuantityPattern = "^(0|[1-9][0-9]{0,21})([.][0-9]{1,6})?$";

    internal SettlementLine? ToDomain() => AccountedQuantity is { Length: <= 29 } text
        && Regex.IsMatch(text, QuantityPattern, RegexOptions.CultureInvariant)
        && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? new(RequirementId, value, EvidenceReference, ShortfallReason, RetentionReason) : null;
}

internal sealed record ExceptionalClosureMaterialDto(Guid RequirementId, string MaterialCode, string MaterialName, string Unit,
    short Precision, DecimalString Approved, string OrdinaryGrossIssued, DecimalString OrdinaryIssued, string Returned, DecimalString Waste,
    DecimalString Replacement, string Overrun, DecimalString Reserved, string Issued, string InstallationTarget);

internal sealed record ExceptionalClosureReservationDto(Guid Id, Guid RequirementId, DecimalString Quantity, RevisionString Version);

internal sealed record ExceptionalClosureBasisDto(Guid JobId, RevisionString JobVersion, RevisionString OriginalRevision,
    RevisionString ApprovedRevision, string ReviewToken, IReadOnlyList<ExceptionalClosureMaterialDto> Materials,
    IReadOnlyList<ExceptionalClosureReservationDto> Reservations, IReadOnlyList<ClosureActivity> Activity)
{
    internal static ExceptionalClosureBasisDto From(ExceptionalClosureBasis row) => new(row.JobId, new(row.JobVersion),
        new(row.OriginalRevision), new(row.ApprovedRevision), row.Token, row.Materials.Select(m => new ExceptionalClosureMaterialDto(
            m.RequirementId, m.MaterialCode, m.MaterialName, m.Unit, m.Precision, new(m.Approved), ClosureMaterialDto.Total(m.OrdinaryGrossIssued), new(m.OrdinaryIssued),
            ClosureMaterialDto.Total(m.Returned), new(m.Waste), new(m.Replacement), ClosureMaterialDto.Total(m.Overrun), new(m.Reserved), ClosureMaterialDto.Total(m.Issued),
            ClosureMaterialDto.Total(m.InstallationTarget))).ToArray(),
        row.Reservations.Select(r => new ExceptionalClosureReservationDto(r.Id, r.RequirementId, new(r.Quantity), new(r.Version))).ToArray(),
        row.Activity);
}

internal sealed record ExceptionalClosureRequestDto(Guid Id, Guid JobId, string Variant, ExceptionalClosureBasisDto Basis,
    IReadOnlyList<ExceptionalClosureLineDto> Lines, string Reason, JobHandoverConfirmation? Confirmation,
    Guid RequestedBy, DateTimeOffset RequestedAt, string Status, ExceptionalClosureDecision? Decision, string? ReviewToken, string? ApprovalBlocker)
{
    internal static ExceptionalClosureRequestDto From(ExceptionalClosureView row) => new(row.Request.Id, row.Request.JobId,
        row.Request.Variant, ExceptionalClosureBasisDto.From(row.Request.Basis), row.Request.Lines.Select(line =>
            new ExceptionalClosureLineDto(line.RequirementId, ClosureMaterialDto.Total(line.AccountedQuantity), line.EvidenceReference, line.ShortfallReason, line.RetentionReason)).ToArray(),
        row.Request.Reason, row.Request.Confirmation, row.Request.RequestedBy, row.Request.RequestedAt,
        row.Decision is null ? "pending" : row.Decision.Approved ? "approved" : "rejected", row.Decision, row.ReviewToken, row.ApprovalBlocker);
}