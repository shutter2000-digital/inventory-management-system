using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Identity;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Identity;
using Microsoft.OpenApi;

namespace Inventory.Api.Users;

internal static partial class UserWriteEndpoints
{
    internal static void MapStaffAccountWrites(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Staff administration");
        Mutation<CreateStaffAccountRequest>(users, "", StaffAccountCommands.Create, CreateAsync);
        Mutation<SetStaffAccountStatusRequest>(users, "/{id}/set-status", StaffAccountCommands.Status, SetStatusAsync);
    }

    private static void Mutation<T>(RouteGroupBuilder group, string path, BusinessAction action,
        Func<StaffAccountCommands, Guid, Guid, T, HttpContext, CancellationToken, Task<IResult>> execute) where T : class
    {
        var create = path.Length == 0;
        group.MapPost(path, async (HttpContext http, StaffAccountCommands commands, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) return Invalid("query", "This endpoint does not accept query parameters.");
            var (id, key, body, failure) = await BusinessMutationTransport.ReadAsync<T>(http, create, 4096, "account", ct);
            return failure ?? await execute(commands, key, id, body!, http, ct);
        })
            .WithName(action.Name).RequirePermissions(action.Permission, PermissionKeys.UsersRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<T>("application/json")
            .Produces<UserDto>(create ? 201 : 200).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (!create)
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(new OpenApiParameter { Name = "id", In = ParameterLocation.Path, Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" } });
                }
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> CreateAsync(StaffAccountCommands commands, Guid key, Guid _, CreateStaffAccountRequest body,
        HttpContext http, CancellationToken ct)
    {
        if (body.Username is null || !UsernamePattern().IsMatch(body.Username))
            return Invalid("username", "Use 3–64 letters, digits, dots, underscores or hyphens, starting with a letter or digit.");
        if (!TryText(body.DisplayName, 200, out var name)) return Invalid("displayName", "Enter a display name of 1–200 characters.");
        if (!TryText(body.Reason, 500, out var reason)) return Invalid("reason", "Enter a reason of 1–500 characters.");
        return Write(http, await commands.CreateAsync(key, body.Username, name, reason, ct));
    }

    private static async Task<IResult> SetStatusAsync(StaffAccountCommands commands, Guid key, Guid id, SetStaffAccountStatusRequest body,
        HttpContext http, CancellationToken ct)
    {
        if (!TryText(body.Reason, 500, out var reason)) return Invalid("reason", "Enter a reason of 1–500 characters.");
        return Write(http, await commands.SetStatusAsync(key, id, body.IsActive, body.ExpectedVersion.Value, reason, ct));
    }

    private static IResult Write(HttpContext http, BusinessResult<StaffAccountView> result) =>
        BusinessMutationTransport.Write(http, result, UserDto.From);

    private static IResult Invalid(string field, string message) =>
        ApiProblems.InvalidRequest(new ApiFieldError(field, ApiErrorCodes.InvalidRequest, message));

    private static bool TryText(string? value, int maximum, out string normalized)
    {
        normalized = value?.Trim() ?? "";
        return normalized.Length > 0 && normalized.Length <= maximum && value?.Any(char.IsControl) == false;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{2,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateStaffAccountRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 3)] string Username,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string DisplayName,
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SetStaffAccountStatusRequest(
    [property: JsonRequired] bool IsActive,
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: JsonRequired, StringLength(500, MinimumLength = 1)] string Reason);
