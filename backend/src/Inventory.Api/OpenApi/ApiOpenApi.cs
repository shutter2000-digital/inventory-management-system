using System.Text.Json.Nodes;
using Inventory.Api.Audit;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Api.Jobs;
using Inventory.Api.Opening;
using Inventory.Api.Stock;
using Inventory.Api.Transactions;
using Inventory.Application.Audit;
using Inventory.Application.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Inventory.Api.OpenApi;

public static class ApiOpenApi
{
    private const string CookieScheme = "staffCookie";

    public static IServiceCollection AddInventoryOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer(DescribeDocument);
            options.AddOperationTransformer(DescribeOperationAsync);
            options.AddSchemaTransformer(DescribeSchema);
        });

    private static Task DescribeDocument(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Info.Title = "IMS HTTP API";
        document.Info.Version = "v1";
        document.Servers = [];
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[CookieScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = "__Host-ims-session",
            Description = "Browser-managed same-origin session cookie. Local HTTP profiles use ims-dev-session or ims-local-session."
        };
        return Task.CompletedTask;
    }

    private static async Task DescribeOperationAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken ct)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        var route = new PathString("/" + context.Description.RelativePath?.TrimStart('/'));
        var isPublic = metadata.OfType<IAllowAnonymous>().Any();
        var csrf = context.Description.HttpMethod is { } method && CsrfValidation.RequiresToken(method);
        if (!isPublic)
        {
            operation.Security =
            [
                new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(CookieScheme, context.Document)] = [] }
            ];
        }
        else
        {
            operation.Security = [];
        }

        if (csrf)
        {
            AddRequiredHeader(operation, AuthConfiguration.CsrfHeader, "Request token from the current antiforgery bootstrap.");
        }

        var permissionGroups = new JsonArray();
        if (!isPublic)
        {
            var provider = context.ApplicationServices.GetRequiredService<IAuthorizationPolicyProvider>();
            var policy = await AuthorizationPolicy.CombineAsync(provider, metadata.OfType<IAuthorizeData>(), metadata.OfType<AuthorizationPolicy>());
            foreach (var requirement in policy?.Requirements.OfType<PermissionRequirement>() ?? [])
            {
                permissionGroups.Add(new JsonObject
                {
                    ["mode"] = requirement.Any ? "any" : "all",
                    ["keys"] = new JsonArray(requirement.Permissions.Select(key => (JsonNode?)JsonValue.Create(key)).ToArray())
                });
            }
        }

        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        operation.Extensions["x-ims-authorization"] = new JsonNodeExtension(new JsonObject
        {
            ["cookieRequired"] = !isPublic,
            ["csrfRequired"] = csrf,
            ["allowsPendingPasswordChange"] = AuthConfiguration.AllowsPendingPasswordChange(route,
                metadata.OfType<AllowInitialPasswordChange>().Any()),
            ["permissionGroups"] = permissionGroups
        });

        if (metadata.OfType<IdempotentOperationContract>().Any())
        {
            AddRequiredHeader(operation, IdempotentOperationContract.KeyHeader, "UUID identifying this deliberate operation.", "uuid");
            foreach (var (status, reply) in operation.Responses ?? [])
            {
                if (status.StartsWith('2') && reply is OpenApiResponse success)
                {
                    success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    success.Headers[IdempotentOperationContract.ReplayHeader] = new OpenApiHeader
                    {
                        Description = "Present with value true when a committed outcome is replayed.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("true")] }
                    };
                }
            }
        }

        if (operation.Responses?.TryGetValue("429", out var response) == true && response is OpenApiResponse limited)
        {
            limited.Headers ??= new Dictionary<string, IOpenApiHeader>();
            limited.Headers["Retry-After"] = new OpenApiHeader
            {
                Description = "When available, seconds until an attempt can be made.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            };
        }
    }

    private static void AddRequiredHeader(OpenApiOperation operation, string name, string description, string? format = null)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = name,
            In = ParameterLocation.Header,
            Required = true,
            Description = description,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = format, MinLength = 1 }
        });
    }

    private static Task DescribeSchema(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken ct)
    {
        // Nullable converter-backed properties still need the scalar schema inside the framework's null wrapper.
        var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        if (type == typeof(DecimalString))
        {
            schema.Type = JsonSchemaType.String;
            schema.Pattern = DecimalString.Pattern;
            schema.Description = "Exact signed decimal with at most 12 integer and six fractional digits.";
        }
        else if (type == typeof(RevisionString))
        {
            schema.Type = JsonSchemaType.String;
            schema.Pattern = RevisionString.Pattern;
            schema.Description = "Opaque nonnegative signed 64-bit revision. Maximum 9223372036854775807.";
        }
        else if (type == typeof(OperationStatusResponse) && schema.Properties?["status"] is OpenApiSchema operationStatus)
        {
            operationStatus.Enum = [JsonValue.Create("committed")];
        }
        else if ((type == typeof(OpeningBatchSummaryDto) || type == typeof(OpeningBatchDto))
            && schema.Properties?.ContainsKey("status") == true)
        {
            schema.Properties["status"] = OpeningEndpoints.StatusSchema();
        }
        else if (type == typeof(JobSummaryDto) && schema.Properties?.ContainsKey("status") == true)
        {
            schema.Properties["status"] = JobEndpoints.StatusSchema();
        }
        else if ((type == typeof(JobReservationsResponseDto) || type == typeof(JobReadinessDto))
            && schema.Properties?.ContainsKey("status") == true)
        {
            schema.Properties["status"] = JobEndpoints.StatusSchema();
        }
        else if (type == typeof(JobClosureEvidenceDto) && schema.Properties?.ContainsKey("status") == true)
        {
            schema.Properties["status"] = StockOpenApi.Choices("completed", "cancelled");
            schema.Properties["previousStatus"] = StockOpenApi.Choices("draft", "active");
        }
        else if (type == typeof(JobMaterialReadinessDto) && schema.Properties?.ContainsKey("coverage") == true)
        {
            schema.Properties["coverage"] = StockOpenApi.NullableChoices("covered", "partiallyCovered", "unallocated");
        }
        else if (type == typeof(AllocationPlanDto) && schema.Properties?.ContainsKey("jobStatus") == true)
        {
            schema.Properties["jobStatus"] = JobEndpoints.StatusSchema();
        }
        else if (type == typeof(AllocationPlanLineDto) && schema.Properties?.ContainsKey("ineligibilityReason") == true)
        {
            schema.Properties["ineligibilityReason"] = JobReservationEndpoints.NullableIneligibilitySchema();
        }
        else if (type == typeof(ReservationEventDto) && schema.Properties?.ContainsKey("kind") == true)
        {
            schema.Properties["kind"] = JobReservationEndpoints.EventKindSchema();
        }
        else if (type == typeof(CommittedReservationLineDto) && schema.Properties?.ContainsKey("eventKind") == true)
        {
            schema.Properties["eventKind"] = JobReservationEndpoints.MutationEventKindSchema();
        }
        else if (type == typeof(StockBalanceDto) && schema.Properties?.ContainsKey("lowStockStatus") == true)
        {
            schema.Properties["lowStockStatus"] = StockOpenApi.Choices(StockQueries.LowStockStatuses);
        }
        else if ((type == typeof(StockPostingDto) || type == typeof(StockMovementDto)) && schema.Properties?.ContainsKey("kind") == true)
        {
            schema.Properties["kind"] = StockOpenApi.Choices(StockQueries.MovementKinds);
            if (type == typeof(StockMovementDto) && schema.Properties.ContainsKey("issueSource"))
            {
                schema.Properties["issueSource"] = StockOpenApi.NullableChoices(StockQueries.IssueSources);
            }
        }
        else if (type == typeof(IssueDispositionDto) && schema.Properties?.ContainsKey("kind") == true)
        {
            schema.Properties["kind"] = StockOpenApi.Choices("reusable_return", "post_issue_waste");
        }
        else if (type == typeof(StockControlSummaryDto) && schema.Properties is { } controlFields)
        {
            controlFields["family"] = StockOpenApi.Choices("writeOff", "postIssueWaste");
            controlFields["status"] = StockOpenApi.Choices("pending", "posted", "rejected");
        }
        else if (type == typeof(StockControlDecisionDto) && schema.Properties?.ContainsKey("outcome") == true)
        {
            schema.Properties["outcome"] = StockOpenApi.Choices("posted", "rejected");
        }
        else if ((type == typeof(StockIssueLineRequest) || type == typeof(CommittedIssueLineDto))
            && schema.Properties?.ContainsKey("kind") == true)
        {
            schema.Properties["kind"] = StockOpenApi.Choices(StockQueries.IssueLineKinds);
        }
        else if (type == typeof(ReceiptRequest) && schema.Properties?["notes"] is OpenApiSchema notes)
        {
            notes.Description = "Required and nonblank when supplierId is omitted or null.";
            schema.AnyOf =
            [
                new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Required = new HashSet<string> { "supplierId" },
                    Properties = new Dictionary<string, IOpenApiSchema>
                        { ["supplierId"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" } }
                },
                new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Required = new HashSet<string> { "notes" },
                    Properties = new Dictionary<string, IOpenApiSchema>
                        { ["notes"] = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = @"\S" } }
                }
            ];
        }
        else if (type == typeof(SessionDto))
        {
            if (schema.Properties?["roles"] is OpenApiSchema { Items: OpenApiSchema roles })
            {
                roles.Enum = [
                    JsonValue.Create(StaffRoles.ManagementApprover), JsonValue.Create(StaffRoles.FactoryManager),
                    JsonValue.Create(StaffRoles.StaffViewer), JsonValue.Create(StaffRoles.OperationalViewer),
                    JsonValue.Create(StaffRoles.SystemAdmin)
                ];
            }
            if (schema.Properties?["permissions"] is OpenApiSchema { Items: OpenApiSchema permissions })
            {
                permissions.Enum = PermissionCatalogue.Definitions.Select(item => (JsonNode)JsonValue.Create(item.Key)).ToList();
            }
        }
        else if ((type == typeof(BusinessAuditEventDto) || type == typeof(SecurityAuditEventDto))
            && schema.Properties?["correlationId"] is OpenApiSchema correlation)
        {
            correlation.Format = null;
            correlation.Pattern = AuditCorrelation.Pattern;
        }
        else if (type == typeof(AuditRedactionDto) && schema.Properties?["reason"] is OpenApiSchema reason)
        {
            reason.Enum = [
                JsonValue.Create(AuditRedaction.Sensitive), JsonValue.Create(AuditRedaction.Unrecognized),
                JsonValue.Create(AuditRedaction.Unreadable)
            ];
        }

        return Task.CompletedTask;
    }
}
