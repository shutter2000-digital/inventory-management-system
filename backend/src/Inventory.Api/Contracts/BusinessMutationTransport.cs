using System.Text.Json;
using Inventory.Application.Transactions;
using Microsoft.AspNetCore.Http.Features;

namespace Inventory.Api.Contracts;

internal static class BusinessMutationTransport
{
    internal static async Task<(Guid Id, Guid Key, T? Request, IResult? Failure)> ReadAsync<T>(
        HttpContext http, bool create, int maximumBytes, string resource, CancellationToken ct) where T : class
    {
        var id = Guid.Empty;
        if (!create && !TryUuid(http.Request.RouteValues["id"] as string, out id))
            return (id, default, null, InvalidId());

        var keys = http.Request.Headers[IdempotentOperationContract.KeyHeader];
        if (keys.Count == 0)
            return (id, default, null, ApiProblems.Create(400, ApiErrorCodes.OperationKeyRequired, "Supply an Idempotency-Key header."));
        if (keys.Count != 1 || !TryUuid(keys[0], out var key))
            return (id, default, null, ApiProblems.Create(400, ApiErrorCodes.InvalidOperationKey, "Supply one nonempty operation UUID."));
        if (!http.Request.HasJsonContentType())
            return (id, key, null, ApiProblems.Create(415, "request.unsupportedMediaType", "Send a JSON request body."));
        if (http.Request.ContentLength > maximumBytes)
            return (id, key, null, TooLarge(resource));
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit
            && (limit.MaxRequestBodySize is null || limit.MaxRequestBodySize > maximumBytes))
        {
            limit.MaxRequestBodySize = maximumBytes;
        }
        try
        {
            if (await http.Request.ReadFromJsonAsync<T>(ct) is { } body) return (id, key, body, null);
        }
        catch (JsonException)
        {
            // All rejected request bodies use the same sanitized shape.
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413)
        {
            return (id, key, null, TooLarge(resource));
        }
        return (id, key, null, ApiProblems.InvalidRequest(new ApiFieldError("body", ApiErrorCodes.InvalidRequest,
            $"Supply the documented {resource} fields.")));
    }

    internal static IResult Write<T, TDto>(HttpContext http, BusinessResult<T> result, Func<T, TDto> project)
    {
        if (result.Failure is { } error)
        {
            return ApiProblems.Create(error.Status, error.Code, error.Title,
                errors: error.Field is null ? null : [new ApiFieldError(error.Field, error.Code, error.Title)]);
        }
        var outcome = result.Outcome!;
        if (result.Replayed) http.Response.Headers[IdempotentOperationContract.ReplayHeader] = "true";
        return outcome.Status == 201 ? Results.Created(outcome.Location!, project(outcome.Body)) : Results.Ok(project(outcome.Body));
    }

    internal static bool TryUuid(string? text, out Guid id)
    {
        id = Guid.Empty;
        return text?.Length == 36 && Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
    }

    internal static IResult InvalidId() =>
        ApiProblems.InvalidRequest(new ApiFieldError("id", ApiErrorCodes.InvalidRequest, "Supply a nonempty resource UUID."));

    private static IResult TooLarge(string resource) => ApiProblems.Create(413, "request.tooLarge", $"The {resource} request is too large.");
}
