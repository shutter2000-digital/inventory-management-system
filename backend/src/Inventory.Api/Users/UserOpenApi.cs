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
