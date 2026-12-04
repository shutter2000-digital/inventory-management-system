using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Transactions;
using Microsoft.OpenApi;

namespace Inventory.Api.Transactions;

internal static class OperationRecoveryEndpoints
{
    internal static void MapOperationRecovery(this RouteGroupBuilder api)
    {
        api.MapGet("/operations/{clientOperationId}", GetOperationAsync)
            .WithName("GetOperationStatus").WithTags("Operations")
            .RequireAuthorization(PermissionPolicies.OperationRecovery)
            .Produces<OperationStatusResponse>()
            .ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Summary = "Recover an operation committed by the current staff member.";
                operation.Description = "The response requires current permission and visibility for the original action. A 404 does not determine the outcome of an in-flight request.";
                if (operation.Parameters?.Single(parameter => parameter.Name == "clientOperationId") is OpenApiParameter id)
                {
                    id.Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
                }

                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> GetOperationAsync(string clientOperationId, IOperationRecovery recovery, CancellationToken ct)
    {
        if (clientOperationId.Length != 36 || !Guid.TryParseExact(clientOperationId, "D", out var id) || id == Guid.Empty)
        {
            return ApiProblems.InvalidRequest(new ApiFieldError("clientOperationId", ApiErrorCodes.InvalidRequest,
                "Supply a nonempty operation UUID."));
        }

        var operation = await recovery.FindAsync(id, ct);
        return operation is null ? ApiProblems.ForStatus(404) :
            Results.Ok(new OperationStatusResponse(operation.OperationId, operation.Operation, "committed",
                operation.CommittedAt, operation.ResultReferences));
    }
}

internal sealed record OperationStatusResponse(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Operation,
    [property: JsonRequired] string Status,
    [property: JsonRequired] DateTimeOffset CommittedAt,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences);
