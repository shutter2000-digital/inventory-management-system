using System.Text.Json.Nodes;
using Inventory.Api.Contracts;
using Microsoft.OpenApi;

namespace Inventory.Api.Users;

internal static class UserOpenApi
{
    internal static RouteHandlerBuilder DescribeUserList(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            Add(operation, "page", new() { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100001", Default = JsonValue.Create(1) },
                "Positive page number; maximum offset 100,000.");
            Add(operation, "pageSize", new() { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100", Default = JsonValue.Create(ListQuery.DefaultPageSize) },
                "Number of accounts per page.");
            Add(operation, "search", new() { Type = JsonSchemaType.String, MaxLength = ListQuery.MaximumSearchLength },
                "Trimmed literal case-insensitive username or display name search.");
            Add(operation, "sort", Choices("username", "displayName"), "Defaults to username; ties use ascending account UUID.");
            Add(operation, "direction", Choices("asc", "desc"), "Defaults to ascending.");
            Add(operation, "active", new() { Type = JsonSchemaType.Boolean }, "Filter active or inactive accounts; omitted includes both.");
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeUserId(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (operation.Parameters?.FirstOrDefault(parameter => parameter.Name == "id" && parameter.In == ParameterLocation.Path)
                is OpenApiParameter id)
                id.Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeUserCreate(this RouteHandlerBuilder endpoint) => Describe(endpoint,
        "Creates an inactive named account with no roles and no credential (enrollmentPending is true), and an optional " +
        "recovery email. The account cannot sign in until a password setup link is used. A taken username returns 409 users.usernameTaken. Records a " +
        "security audit event with the reason in the same transaction.");

    internal static RouteHandlerBuilder DescribeUserStatus(this RouteHandlerBuilder endpoint) => Describe(endpoint,
        "Activates or deactivates an account at expectedVersion. Deactivating yourself or the last active System " +
        "Administrator returns 403 users.privilegeChangeDenied. A changed account returns 409 resource.staleVersion; " +
        "reload it before retrying. A change increments the version, revokes the account's sessions and records a " +
        "security audit event.");

    internal static RouteHandlerBuilder DescribeUserRoles(this RouteHandlerBuilder endpoint) => Describe(endpoint,
        "Replaces the account's predefined roles at expectedVersion. Changing your own roles, removing the last active " +
        "System Administrator, unknown or repeated roles, and business-role grants without verified approval evidence " +
        "return 403 users.privilegeChangeDenied. A changed account returns 409 resource.staleVersion. A change " +
        "increments the version, revokes the account's sessions and records a security audit event.");

    internal static RouteHandlerBuilder DescribeUserEmail(this RouteHandlerBuilder endpoint) => Describe(endpoint,
        "Sets or removes (null) the account's recovery email at expectedVersion. The address is never returned; reads show " +
        "only recoveryEmailHint. A change increments the version, signs the account out, withdraws any open password link " +
        "and records a security audit event with the reason. Changing your own address returns 403 users.privilegeChangeDenied.");

    internal static RouteHandlerBuilder DescribePasswordLink(this RouteHandlerBuilder endpoint) => Describe(endpoint,
        "Emails a one-time password link to the account's recovery email: a setup link when the account has no password, " +
        "otherwise a reset link. The current password keeps working until the link is used. A new link withdraws the " +
        "previous one. Returns 409 recovery.accountInactive or recovery.emailMissing, 503 recovery.unavailable when email " +
        "recovery is not configured, and 502 recovery.deliveryFailed when sending fails (the link is withdrawn). " +
        "The link and its secret never appear in the response.");

    private static RouteHandlerBuilder Describe(RouteHandlerBuilder endpoint, string description) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Description = description;
            return Task.CompletedTask;
        });

    private static OpenApiSchema Choices(params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Enum = values.Select(value => (JsonNode)JsonValue.Create(value)).ToList()
    };

    private static void Add(OpenApiOperation operation, string name, OpenApiSchema schema, string description)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter { Name = name, In = ParameterLocation.Query, Schema = schema, Description = description });
    }
}
