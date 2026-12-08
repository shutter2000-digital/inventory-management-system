using System.Globalization;
using System.Text.Json.Nodes;
using Inventory.Api.Contracts;
using Inventory.Domain.Catalogue;
using Microsoft.OpenApi;

namespace Inventory.Api.Stock;

internal static class StockOpenApi
{
    internal static RouteHandlerBuilder DescribeReceipt(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Description = "Posts a verified delivery atomically. A linked supplier must be active and requires suppliers.read. " +
                "When supplierId is omitted or null, supply nonblank notes explaining the exception. " +
                "The effective date for a new receipt must be the current Colombo business date.";
            if (operation.Responses?["201"] is OpenApiResponse success)
            {
                success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                success.Headers["Location"] = new OpenApiHeader
                {
                    Description = "Application-relative URL of the committed physical posting.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                };
            }
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeIssue(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Description = "Atomically posts a source-aware physical stock issue with 1-100 ordered lines " +
                "(reserved job consumption, unreserved job issue within remaining approved demand, or authorized non-job purpose). " +
                "Job-linked lines additionally require jobs.read and an active approved job (public activation stays gated pending Q-05). " +
                "Combined physical and reservation updates advance both physicalVersion and version once per affected material. " +
                "An explicit effectiveDate for a new issue must equal the current Colombo business date.";
            if (operation.Responses?["201"] is OpenApiResponse success)
            {
                success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                success.Headers["Location"] = new OpenApiHeader
                {
                    Description = "Application-relative URL of the committed physical issue posting.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                };
            }
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeReturn(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Description = "Posts 1-100 ordered verified reusable returns against committed original issue movements. " +
                "Job-linked sources require jobs.read. Repeated sources share cumulative capacity. Each quantity restores available stock " +
                "and reduces effective job-issued quantity where applicable. Reservations are unchanged. " +
                "An explicit effectiveDate for a new return must equal the current Colombo business date.";
            if (operation.Responses?["201"] is OpenApiResponse success)
            {
                success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                success.Headers["Location"] = new OpenApiHeader
                {
                    Description = "Application-relative URL of the committed reusable-return posting.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                };
            }
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeDispositions(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Description = "Returns the original issue's historical unit, current disposition capacity and paged reusable-return history. " +
                "Job-linked sources require jobs.read. History is ordered newest first by recorded timestamp, event number and UUID.";
            AddQuery(operation, "page", BoundedInteger(1, ListQuery.MaximumOffset + 1), "Positive page with an offset of at most 100,000.");
            AddQuery(operation, "pageSize", BoundedInteger(ListQuery.DefaultPageSize, ListQuery.MaximumPageSize), "Page size from 1 to 100.");
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeStockDetail<T>(this RouteHandlerBuilder endpoint, string key) =>
        endpoint.Produces<T>().ProducesApiProblems(400, 401, 403, 404).AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            if (operation.Parameters.FirstOrDefault(parameter => parameter.In == ParameterLocation.Path && parameter.Name == key)
                is OpenApiParameter id)
                id.Schema = Uuid();
            else
                operation.Parameters.Add(new OpenApiParameter
                    { In = ParameterLocation.Path, Name = key, Required = true, Schema = Uuid() });
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeStockLookup(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            AddQuery(operation, "code", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = CatalogueText.CodeLength },
                "Exact active material code. Percent-encode it as a query parameter.", required: true);
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder DescribeStockList(this RouteHandlerBuilder endpoint, bool balances) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            AddQuery(operation, "page", BoundedInteger(1, ListQuery.MaximumOffset + 1), "Positive page with an offset of at most 100,000.");
            AddQuery(operation, "pageSize", BoundedInteger(ListQuery.DefaultPageSize, ListQuery.MaximumPageSize), "Page size from 1 to 100.");
            AddQuery(operation, "search", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = ListQuery.MaximumSearchLength },
                balances ? "Literal case-insensitive material name or code search."
                    : "Literal case-insensitive delivery reference search. Requires suppliers.read.");
            AddQuery(operation, "sort", Choices(balances ? StockQueries.BalanceSorts : [StockQueries.MovementSort]),
                balances ? "Defaults to name." : "Orders by effective date, then recorded timestamp, posting UUID and line number.");
            AddQuery(operation, "direction", Choices("asc", "desc"), balances
                ? "Defaults to ascending, with UUID as the tie-breaker."
                : "Defaults to descending. Line order within a posting is always ascending.");
            if (balances)
            {
                AddQuery(operation, "categoryId", Uuid(), "Filter by material category.");
                AddQuery(operation, "active", new OpenApiSchema { Type = JsonSchemaType.Boolean }, "Filter active or archived materials.");
                AddQuery(operation, "openingStatus", Choices(StockQueries.OpeningStatuses), "Filter by durable opening establishment.");
                AddQuery(operation, "lowStock", Choices(StockQueries.LowStockStatuses), "Filter by low-stock status.");
            }
            else
            {
                AddQuery(operation, "materialId", Uuid(), "Filter by material, including archived materials.");
                AddQuery(operation, "supplierId", Uuid(), "Filter by supplier, including archived suppliers. Requires suppliers.read.");
                AddQuery(operation, "jobId", Uuid(), "Filter by job UUID for job-linked issues and returns. Requires jobs.read.");
                AddQuery(operation, "type", Choices(StockQueries.MovementKinds), "Filter by physical movement kind.");
                AddQuery(operation, "from", Date(), "Inclusive lower effective-date bound.");
                AddQuery(operation, "to", Date(), "Inclusive upper effective-date bound.");
            }
            return Task.CompletedTask;
        });

    internal static OpenApiSchema Choices(params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Enum = values.Select(value => (JsonNode)JsonValue.Create(value)).ToList()
    };

    internal static OpenApiSchema NullableChoices(params string[] values) => new()
    {
        OneOf =
        [
            new OpenApiSchema { Type = JsonSchemaType.Null },
            Choices(values)
        ]
    };

    internal static OpenApiSchema Uuid() => new() { Type = JsonSchemaType.String, Format = "uuid" };
    internal static OpenApiSchema Date() => new() { Type = JsonSchemaType.String, Format = "date" };

    internal static OpenApiSchema BoundedInteger(int fallback, int maximum) => new()
    {
        Type = JsonSchemaType.Integer, Default = JsonValue.Create(fallback), Minimum = "1",
        Maximum = maximum.ToString(CultureInfo.InvariantCulture)
    };

    internal static void AddQuery(OpenApiOperation operation, string name, OpenApiSchema schema, string description, bool required = false)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
            { Name = name, In = ParameterLocation.Query, Schema = schema, Description = description, Required = required });
    }
}
