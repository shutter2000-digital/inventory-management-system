using System.Globalization;
using System.Text.Json.Nodes;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Domain.Catalogue;
using Microsoft.OpenApi;

namespace Inventory.Api.Catalogue;

internal static class CatalogueOpenApi
{
    internal static RouteHandlerBuilder DescribeCatalogueList<TFull, TRestricted>(this RouteHandlerBuilder endpoint, CatalogueListScope scope) =>
        endpoint.Produces<PageResponse<TFull>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer(async (operation, context, ct) =>
            {
                if (operation.Responses?["200"] is OpenApiResponse success && success.Content?["application/json"] is { } content)
                {
                    var restricted = await context.GetOrCreateSchemaAsync(typeof(PageResponse<TRestricted>), cancellationToken: ct);
                    content.Schema = new OpenApiSchema
                    {
                        AnyOf = [content.Schema!, restricted],
                        Description = "The server selects the full or restricted page based on the current account scope."
                    };
                }

                DescribeListParameters(operation, suppliers: false);
                if (scope == CatalogueListScope.Materials)
                {
                    AddQuery(operation, "categoryId", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }, "Full scope only.");
                    AddQuery(operation, "openingStatus", Choices("pending", "established"), "Full scope only.");
                }
            });

    internal static RouteHandlerBuilder DescribeSupplierList(this RouteHandlerBuilder endpoint) =>
        endpoint.Produces<PageResponse<SupplierDto>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribeListParameters(operation, suppliers: true);
                return Task.CompletedTask;
            });

    internal static RouteHandlerBuilder DescribeCatalogueDetail<T>(this RouteHandlerBuilder endpoint) =>
        endpoint.Produces<T>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribeId(operation);
                return Task.CompletedTask;
            });

    internal static RouteHandlerBuilder DescribeCatalogueLookup(this RouteHandlerBuilder endpoint) =>
        endpoint.Produces<OperationalMaterialLookup>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                AddQuery(operation, "code", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = CatalogueText.CodeLength },
                    "Required material code. Percent-encode it as a query parameter.", required: true);
                return Task.CompletedTask;
            });

    internal static RouteHandlerBuilder DescribeCatalogueMutation(this RouteHandlerBuilder endpoint, bool created) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (created && operation.Responses?["201"] is OpenApiResponse success)
            {
                success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                success.Headers["Location"] = new OpenApiHeader
                {
                    Description = "Application-relative URL of the resource created by the committed operation.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                };
            }
            if (!created) DescribeId(operation);
            return Task.CompletedTask;
        });

    private static void DescribeId(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        var schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
        if (operation.Parameters.FirstOrDefault(parameter => parameter.In == ParameterLocation.Path && parameter.Name == "id")
            is OpenApiParameter path)
        {
            path.Schema = schema;
        }
        else
        {
            operation.Parameters.Add(new OpenApiParameter { In = ParameterLocation.Path, Name = "id", Required = true, Schema = schema });
        }
    }

    private static OpenApiSchema Choices(params string[] options) => new()
    {
        Type = JsonSchemaType.String,
        Enum = options.Select(value => (JsonNode)JsonValue.Create(value)).ToList()
    };

    private static void DescribeListParameters(OpenApiOperation operation, bool suppliers)
    {
        var page = new OpenApiSchema { Type = JsonSchemaType.Integer, Default = JsonValue.Create(1) };
        var pageSize = new OpenApiSchema { Type = JsonSchemaType.Integer, Default = JsonValue.Create(ListQuery.DefaultPageSize) };
        if (suppliers)
        {
            page.Minimum = pageSize.Minimum = "1";
            page.Maximum = (ListQuery.MaximumOffset + 1).ToString(CultureInfo.InvariantCulture);
            pageSize.Maximum = ListQuery.MaximumPageSize.ToString(CultureInfo.InvariantCulture);
        }
        AddQuery(operation, "page", page, "Positive page number with an offset of at most 100,000.");
        AddQuery(operation, "pageSize", pageSize, "Page size from 1 to 100.");
        AddQuery(operation, "search", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 128 },
            suppliers ? "Literal case-insensitive supplier name or code search." : "Literal case-insensitive search.");
        AddQuery(operation, "sort", Choices("name", "code"),
            suppliers ? "Defaults to name." : "Defaults to name. Restricted unit options accept name only.");
        AddQuery(operation, "direction", Choices("asc", "desc"), "Defaults to ascending.");
        AddQuery(operation, "active", new OpenApiSchema { Type = JsonSchemaType.Boolean },
            suppliers ? "Filter active or archived suppliers." : "Full scope only. Filter active or archived records.");
    }

    private static void AddQuery(OpenApiOperation operation, string name, OpenApiSchema schema, string description, bool required = false)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = name, In = ParameterLocation.Query, Schema = schema, Description = description, Required = required
        });
    }
}
