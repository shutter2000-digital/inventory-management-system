using System.Text.Json.Nodes;
using Inventory.Api.Contracts;
using Microsoft.OpenApi;

namespace Inventory.Api.Audit;

internal static class AuditOpenApi
{
    internal static RouteHandlerBuilder DescribeAuditList(this RouteHandlerBuilder endpoint, string scope) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Description = $"Read-only {scope} audit history. Values that may hold credentials, recovery secrets, "
                + "contact details or unrecognized content are withheld and listed in redactions.";
            Add(operation, "page", new() { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100001", Default = JsonValue.Create(1) },
                "Positive page number; maximum offset 100,000.");
            Add(operation, "pageSize", new() { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100", Default = JsonValue.Create(ListQuery.DefaultPageSize) },
                "Number of events per page.");
            Add(operation, "sort", Choices("recordedAt"), "Events sort by recording instant; ties use the event UUID.");
            Add(operation, "direction", Choices("asc", "desc"), "Defaults to descending (newest first).");
            Add(operation, "actorId", new() { Type = JsonSchemaType.String, Format = "uuid" }, "Exact acting staff account.");
            Add(operation, "action", new() { Type = JsonSchemaType.String, MaxLength = 128, Pattern = "^[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z0-9_]+)*$" },
                "Exact action code.");
            Add(operation, "targetType", new() { Type = JsonSchemaType.String, MaxLength = 64, Pattern = "^[a-z][a-z0-9_]{0,63}$" },
                "Exact target type.");
            Add(operation, "targetId", new() { Type = JsonSchemaType.String, MinLength = 1, MaxLength = AuditEndpoints.MaximumTargetIdLength },
                "Exact target identifier.");
            Add(operation, "from", new() { Type = JsonSchemaType.String, Format = "date-time" },
                "Inclusive UTC instant, such as 2026-01-31T00:00:00Z.");
            Add(operation, "to", new() { Type = JsonSchemaType.String, Format = "date-time" },
                "Exclusive UTC instant; must be later than from.");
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
