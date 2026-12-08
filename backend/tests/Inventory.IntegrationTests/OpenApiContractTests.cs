using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class OpenApiContractTests
{
    [Fact]
    public async Task PublishesDeterministicContractWithoutDatabase()
    {
        await using var host = new InventoryTestHost("Development");
        using var client = host.CreateClient();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        foreach (var key in new[] { "ConnectionStrings:InventoryRuntime", "ConnectionStrings:InventoryMigrations", "DATABASE_URL", "DATABASE_MIGRATION_URL" })
        {
            Assert.True(string.IsNullOrWhiteSpace(configuration[key]));
        }

        using var first = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        using var second = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var bytes = CanonicalBytes(first.RootElement);
        Assert.Equal(bytes, CanonicalBytes(second.RootElement));
        var parsed = OpenApiDocument.Parse(first.RootElement.GetRawText(), "json");
        Assert.NotNull(parsed.Document);
        Assert.NotNull(parsed.Diagnostic);
        Assert.Empty(parsed.Diagnostic.Errors);
        var root = first.RootElement;
        Assert.StartsWith("3.1.", root.GetProperty("openapi").GetString());
        Assert.False(root.TryGetProperty("servers", out _));
        var paths = root.GetProperty("paths");
        Assert.Equal(new[]
        {
            "/api/v1/audit/business", "/api/v1/audit/security",
            "/api/v1/auth/change-password", "/api/v1/auth/csrf", "/api/v1/auth/login",
            "/api/v1/auth/logout", "/api/v1/auth/me",
            "/api/v1/categories", "/api/v1/categories/{id}", "/api/v1/categories/{id}/archive",
            "/api/v1/dashboard",
            "/api/v1/jobs", "/api/v1/jobs/reservations/reallocate", "/api/v1/jobs/{id}",
            "/api/v1/jobs/{id}/activate", "/api/v1/jobs/{id}/allocation-plan", "/api/v1/jobs/{id}/cancel",
            "/api/v1/jobs/{id}/complete",
            "/api/v1/jobs/{id}/exceptional-closure-requests", "/api/v1/jobs/{id}/exceptional-closure-requests/basis",
            "/api/v1/jobs/{id}/exceptional-closure-requests/{requestId}",
            "/api/v1/jobs/{id}/exceptional-closure-requests/{requestId}/approve", "/api/v1/jobs/{id}/exceptional-closure-requests/{requestId}/reject",
            "/api/v1/jobs/{id}/overrun-requests", "/api/v1/jobs/{id}/overrun-requests/requirements/{requirementId}",
            "/api/v1/jobs/{id}/overrun-requests/{requestId}", "/api/v1/jobs/{id}/overrun-requests/{requestId}/approve",
            "/api/v1/jobs/{id}/overrun-requests/{requestId}/reject", "/api/v1/jobs/{id}/readiness",
            "/api/v1/jobs/{id}/requirement-reduction-requests", "/api/v1/jobs/{id}/requirement-reduction-requests/{requestId}",
            "/api/v1/jobs/{id}/requirement-reduction-requests/{requestId}/approve",
            "/api/v1/jobs/{id}/requirement-reduction-requests/{requestId}/reject",
            "/api/v1/jobs/{id}/requirement-revisions/{revision}",
            "/api/v1/jobs/{id}/requirements/{materialId}", "/api/v1/jobs/{id}/reservations",
            "/api/v1/jobs/{id}/reservations/release", "/api/v1/jobs/{id}/reservations/{reservationId}/events",
            "/api/v1/jobs/{id}/waste-replacement-requests", "/api/v1/jobs/{id}/waste-replacement-requests/sources/{wasteId}",
            "/api/v1/jobs/{id}/waste-replacement-requests/{requestId}", "/api/v1/jobs/{id}/waste-replacement-requests/{requestId}/approve",
            "/api/v1/jobs/{id}/waste-replacement-requests/{requestId}/reject",
            "/api/v1/materials", "/api/v1/materials/lookup", "/api/v1/materials/{id}", "/api/v1/materials/{id}/archive",
            "/api/v1/opening/batches", "/api/v1/opening/batches/{id}", "/api/v1/opening/batches/{id}/approve",
            "/api/v1/opening/batches/{id}/reject", "/api/v1/opening/batches/{id}/submit",
            "/api/v1/operations/{clientOperationId}",
            "/api/v1/reports/discrepancies", "/api/v1/reports/discrepancies/counts", "/api/v1/reports/job-usage", "/api/v1/reports/job-usage/export",
            "/api/v1/reports/movements", "/api/v1/reports/movements/export", "/api/v1/reports/returns-waste",
            "/api/v1/reports/returns-waste/export", "/api/v1/reports/stock-balances", "/api/v1/reports/stock-balances/export",
            "/api/v1/roles",
            "/api/v1/stock/adjustments", "/api/v1/stock/adjustments/{id}", "/api/v1/stock/adjustments/{id}/approve",
            "/api/v1/stock/adjustments/{id}/reject", "/api/v1/stock/balances", "/api/v1/stock/balances/{materialId}",
            "/api/v1/stock/corrections", "/api/v1/stock/corrections/targets/movements/{movementId}",
            "/api/v1/stock/corrections/{id}", "/api/v1/stock/corrections/{id}/approve", "/api/v1/stock/corrections/{id}/reject",
            "/api/v1/stock/counts", "/api/v1/stock/counts/{id}", "/api/v1/stock/issues",
            "/api/v1/stock/issues/{movementId}/dispositions", "/api/v1/stock/lookup",
            "/api/v1/stock/movements", "/api/v1/stock/movements/{id}", "/api/v1/stock/post-issue-waste-requests",
            "/api/v1/stock/post-issue-waste-requests/contexts/{issueMovementId}", "/api/v1/stock/post-issue-waste-requests/{id}",
            "/api/v1/stock/post-issue-waste-requests/{id}/approve", "/api/v1/stock/post-issue-waste-requests/{id}/reject",
            "/api/v1/stock/postings/{id}", "/api/v1/stock/receipts", "/api/v1/stock/returns",
            "/api/v1/stock/write-off-requests", "/api/v1/stock/write-off-requests/{id}",
            "/api/v1/stock/write-off-requests/{id}/approve", "/api/v1/stock/write-off-requests/{id}/reject",
            "/api/v1/suppliers", "/api/v1/suppliers/{id}", "/api/v1/suppliers/{id}/archive",
            "/api/v1/units", "/api/v1/units/{id}", "/api/v1/units/{id}/archive",
            "/api/v1/users", "/api/v1/users/{id}", "/api/v1/users/{id}/set-status", "/health/live"
        }, paths.EnumerateObject().Select(path => path.Name).Order(StringComparer.Ordinal));
        var ids = paths.EnumerateObject().SelectMany(path => path.Value.EnumerateObject())
            .Select(method => method.Value.GetProperty("operationId").GetString()).ToArray();
        Assert.Equal(117, ids.Length);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.True(paths.TryGetProperty("/api/v1/jobs/{id}/activate", out _));
        Assert.True(paths.TryGetProperty("/api/v1/stock/issues", out _));
        Assert.False(paths.TryGetProperty("/api/v1/stock/issue-waste", out _));
        Assert.False(paths.TryGetProperty("/api/v1/jobs/{id}/exceptional-closure", out _));

        var cookie = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("staffCookie");
        Assert.Equal("cookie", cookie.GetProperty("in").GetString());
        Assert.Equal("apiKey", cookie.GetProperty("type").GetString());
        Assert.Equal("__Host-ims-session", cookie.GetProperty("name").GetString());

        var csrf = paths.GetProperty("/api/v1/auth/csrf").GetProperty("get");
        var login = paths.GetProperty("/api/v1/auth/login").GetProperty("post");
        var me = paths.GetProperty("/api/v1/auth/me").GetProperty("get");
        var logout = paths.GetProperty("/api/v1/auth/logout").GetProperty("post");
        var change = paths.GetProperty("/api/v1/auth/change-password").GetProperty("post");
        AssertAccess(csrf, cookieRequired: false, csrfRequired: false, pendingPasswordChange: true);
        AssertAccess(login, cookieRequired: false, csrfRequired: true, pendingPasswordChange: false);
        AssertAccess(me, cookieRequired: true, csrfRequired: false, pendingPasswordChange: true);
        AssertAccess(logout, cookieRequired: true, csrfRequired: true, pendingPasswordChange: true);
        AssertAccess(change, cookieRequired: true, csrfRequired: true, pendingPasswordChange: true);
        AssertAccess(paths.GetProperty("/health/live").GetProperty("get"), cookieRequired: false,
            csrfRequired: false, pendingPasswordChange: true);
        Assert.False(logout.GetProperty("responses").GetProperty("204").TryGetProperty("content", out _));
        Assert.True(login.GetProperty("responses").GetProperty("429").GetProperty("headers").TryGetProperty("Retry-After", out _));

        foreach (var (operation, fields) in new[]
        {
            (login, new[] { "password", "username" }), (change, new[] { "currentPassword", "newPassword" })
        })
        {
            var body = operation.GetProperty("requestBody");
            Assert.True(body.GetProperty("required").GetBoolean());
            var schema = Resolve(root, body.GetProperty("content").GetProperty("application/json").GetProperty("schema"));
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(fields, schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).Order());
        }

        var session = ResponseSchema(root, me, "200", "application/json");
        var sessionFields = session.GetProperty("properties");
        Assert.Equal(new[] { "displayName", "mustChangePassword", "permissions", "roles", "userId", "username" },
            session.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal));
        Assert.Equal("uuid", sessionFields.GetProperty("userId").GetProperty("format").GetString());
        Assert.Equal("array", sessionFields.GetProperty("permissions").GetProperty("type").GetString());
        Assert.Equal(PermissionCatalogue.Definitions.Length,
            sessionFields.GetProperty("permissions").GetProperty("items").GetProperty("enum").GetArrayLength());
        var problem = ResponseSchema(root, me, "401", "application/problem+json");
        var fieldsRequired = problem.GetProperty("required").EnumerateArray().Select(item => item.GetString());
        Assert.Contains("traceId", fieldsRequired);
        Assert.Contains("code", fieldsRequired);
        Assert.Contains(problem.GetProperty("properties").GetProperty("errors").GetProperty("type").EnumerateArray(),
            type => type.GetString() == "array");

        AssertCatalogue(root, paths);
        AssertStaffAccountReads(root, paths);
        AssertAuditReads(root, paths);
        AssertJobs(root, paths);
        AssertJobClosure(root, paths);
        var recovery = paths.GetProperty("/api/v1/operations/{clientOperationId}").GetProperty("get");
        AssertAccess(recovery, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal("GetOperationStatus", recovery.GetProperty("operationId").GetString());
        Assert.Equal("uuid", Assert.Single(recovery.GetProperty("parameters").EnumerateArray())
            .GetProperty("schema").GetProperty("format").GetString());
        var recoveryFields = ResponseSchema(root, recovery, "200", "application/json").GetProperty("properties");
        Assert.Equal(new[] { "committedAt", "operation", "operationId", "resultReferences", "status" },
            recoveryFields.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("committed", Assert.Single(recoveryFields.GetProperty("status").GetProperty("enum").EnumerateArray()).GetString());
        AssertOpening(root, paths);
        AssertSuppliers(root, paths);
        AssertStock(root, paths);
        AssertStockControls(root, paths);

        // The generation script sets this only for this isolated test and points it at a temporary artifact.
        await ExportAsync("IMS_OPENAPI_EXPORT_FILE", bytes);
    }

    private static void AssertStockControls(JsonElement root, JsonElement paths)
    {
        foreach (var (collection, submit, jobScoped) in new[]
        {
            ("/api/v1/stock/write-off-requests", PermissionKeys.StockWriteOffRequest, false),
            ("/api/v1/stock/post-issue-waste-requests", PermissionKeys.StockPostIssueWasteRequest, true)
        })
        {
            var list = paths.GetProperty(collection).GetProperty("get");
            AssertAccess(list, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
            Assert.Equal(new[] { "materialId", "page", "pageSize", "requestedFrom", "requestedTo", "scope", "status" },
                list.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
            foreach (var (suffix, expectedFields) in new[]
            {
                ("", jobScoped
                    ? new[] { "evidence", "expectedJobVersion", "expectedSourceToken", "issueMovementId", "quantity", "reason", "verificationNote" }
                    : new[] { "evidence", "expectedPhysicalVersion", "expectedStockVersion", "inspectionNote", "materialId", "quantity", "reason" }),
                ("/{id}/approve", new[] { "expectedVersion", "reason", "reviewToken" }),
                ("/{id}/reject", new[] { "expectedVersion", "reason" })
            })
            {
                var write = paths.GetProperty(collection + suffix).GetProperty("post");
                AssertAccess(write, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
                var create = suffix.Length == 0;
                var grants = SupplierPermissionKeys(write);
                Assert.Contains(create ? submit : PermissionKeys.DirectorDecide, grants);
                if (jobScoped) Assert.Contains(PermissionKeys.JobsRead, grants);
                var body = Resolve(root, write.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema"));
                Assert.False(body.GetProperty("additionalProperties").GetBoolean());
                Assert.Equal(expectedFields, body.GetProperty("required").EnumerateArray().Select(x => x.GetString()).Order(StringComparer.Ordinal));
                Assert.True(write.GetProperty("responses").GetProperty(create ? "201" : "200").GetProperty("headers")
                    .TryGetProperty("Idempotency-Replayed", out _));
            }
        }
    }

    private static void AssertStaffAccountReads(JsonElement root, JsonElement paths)
    {
        foreach (var path in new[] { "/api/v1/users", "/api/v1/users/{id}", "/api/v1/roles" })
        {
            var read = paths.GetProperty(path).GetProperty("get");
            AssertAccess(read, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
            var group = Assert.Single(read.GetProperty("x-ims-authorization").GetProperty("permissionGroups").EnumerateArray());
            Assert.Equal(path.EndsWith("roles", StringComparison.Ordinal) ? "any" : "all", group.GetProperty("mode").GetString());
            Assert.Equal(path.EndsWith("roles", StringComparison.Ordinal)
                    ? new[] { PermissionKeys.UsersRead, PermissionKeys.UsersRolesAssign } : [PermissionKeys.UsersRead],
                group.GetProperty("keys").EnumerateArray().Select(key => key.GetString()));
        }
        var detail = paths.GetProperty("/api/v1/users/{id}").GetProperty("get");
        var user = ResponseSchema(root, detail, "200", "application/json");
        Assert.Equal(new[] { "createdAt", "displayName", "id", "isActive", "mustChangePassword", "roleCodes", "updatedAt", "username", "version" },
            user.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("string", Resolve(root, user.GetProperty("properties").GetProperty("version")).GetProperty("type").GetString());
        Assert.Equal("uuid", Assert.Single(detail.GetProperty("parameters").EnumerateArray()).GetProperty("schema").GetProperty("format").GetString());
        var list = paths.GetProperty("/api/v1/users").GetProperty("get");
        Assert.Equal(new[] { "active", "direction", "page", "pageSize", "search", "sort" },
            list.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).Order());
        Assert.False(paths.TryGetProperty("/api/v1/auth/complete-recovery", out _));
        Assert.False(paths.TryGetProperty("/api/v1/users/{id}/password-reset", out _));
        Assert.False(paths.TryGetProperty("/api/v1/users/{id}/roles", out _));
        foreach (var (path, method, permission) in new[]
        {
            ("/api/v1/users", "post", PermissionKeys.UsersCreate),
            ("/api/v1/users/{id}/set-status", "post", PermissionKeys.UsersStatusManage)
        })
        {
            var write = paths.GetProperty(path).GetProperty(method);
            AssertAccess(write, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
            var group = Assert.Single(write.GetProperty("x-ims-authorization").GetProperty("permissionGroups").EnumerateArray());
            Assert.Equal("all", group.GetProperty("mode").GetString());
            Assert.Equal(new[] { permission, PermissionKeys.UsersRead },
                group.GetProperty("keys").EnumerateArray().Select(key => key.GetString()));
            Assert.Contains(write.GetProperty("parameters").EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == "Idempotency-Key" && parameter.GetProperty("required").GetBoolean());
        }
    }

    private static void AssertAuditReads(JsonElement root, JsonElement paths)
    {
        foreach (var (path, permission, operationId, actorFields, detailFields) in new[]
        {
            ("/api/v1/audit/business", PermissionKeys.AuditBusinessRead, "ListBusinessAuditEvents",
                new[] { "displayName", "id" }, new[] { "after", "before", "redactions", "relatedReferences" }),
            ("/api/v1/audit/security", PermissionKeys.AuditSecurityRead, "ListSecurityAuditEvents",
                new[] { "displayName", "id", "username" }, new[] { "after", "approvalReference", "before", "redactions" })
        })
        {
            // History is immutable through the API: each audit resource exposes GET only.
            Assert.Equal("get", Assert.Single(paths.GetProperty(path).EnumerateObject()).Name);
            var read = paths.GetProperty(path).GetProperty("get");
            Assert.Equal(operationId, read.GetProperty("operationId").GetString());
            AssertAccess(read, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
            var group = Assert.Single(read.GetProperty("x-ims-authorization").GetProperty("permissionGroups").EnumerateArray());
            Assert.Equal("all", group.GetProperty("mode").GetString());
            Assert.Equal([permission], group.GetProperty("keys").EnumerateArray().Select(key => key.GetString()));
            Assert.Equal(new[] { "action", "actorId", "direction", "from", "page", "pageSize", "sort", "targetId", "targetType", "to" },
                read.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString())
                    .Order(StringComparer.Ordinal));

            var page = ResponseSchema(root, read, "200", "application/json");
            var item = Resolve(root, page.GetProperty("properties").GetProperty("items").GetProperty("items"));
            var fields = item.GetProperty("properties");
            Assert.Equal(new[] { "action", "actor", "correlationId", "id", "reason", "recordedAt", "targetId", "targetType" }
                    .Concat(detailFields).Order(StringComparer.Ordinal),
                fields.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(fields.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal),
                item.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal));
            var actor = Resolve(root, fields.GetProperty("actor").GetProperty("oneOf").EnumerateArray()
                .Single(option => option.TryGetProperty("$ref", out _)));
            Assert.Equal(actorFields, actor.GetProperty("properties").EnumerateObject().Select(property => property.Name)
                .Order(StringComparer.Ordinal));
            // Trace-derived correlation IDs are not RFC 4122 UUIDs, so clients must not validate them as uuid.
            var correlation = fields.GetProperty("correlationId");
            Assert.False(correlation.TryGetProperty("format", out _));
            Assert.Equal("^[0-9a-f]{32}$", correlation.GetProperty("pattern").GetString());
            var redaction = Resolve(root, fields.GetProperty("redactions").GetProperty("items"));
            Assert.Equal(new[] { "sensitive", "unreadable", "unrecognized" }, redaction.GetProperty("properties")
                .GetProperty("reason").GetProperty("enum").EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal));
        }
    }

    private static void AssertJobs(JsonElement root, JsonElement paths)
    {
        const string jobs = "/api/v1/jobs";
        foreach (var path in new[] { jobs, jobs + "/{id}", jobs + "/{id}/requirement-revisions/{revision}" })
        {
            var read = paths.GetProperty(path).GetProperty("get");
            AssertAccess(read, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
            Assert.Equal(PermissionKeys.JobsRead, Assert.Single(SupplierPermissionKeys(read)));
        }

        foreach (var (path, method, status, fields, permission) in new[]
        {
            (jobs, "post", "201", new[] { "jobCardReference", "requirements", "title" }, PermissionKeys.JobsCreate),
            (jobs + "/{id}/requirements/{materialId}", "put", "200",
                new[] { "expectedJobVersion", "expectedRequirementVersion", "reason", "requiredQuantity" }, PermissionKeys.JobsUpdate)
        })
        {
            var write = paths.GetProperty(path).GetProperty(method);
            AssertAccess(write, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
            Assert.Equal(new[] { permission, PermissionKeys.JobsRead }.Order(StringComparer.Ordinal),
                SupplierPermissionKeys(write).Order(StringComparer.Ordinal));
            Assert.True(write.GetProperty("responses").GetProperty(status).GetProperty("headers")
                .TryGetProperty("Idempotency-Replayed", out _));
            Assert.Contains(write.GetProperty("parameters").EnumerateArray(), value =>
                value.GetProperty("name").GetString() == "Idempotency-Key" && value.GetProperty("required").GetBoolean());
            var body = Resolve(root, write.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema"));
            Assert.False(body.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(fields, body.GetProperty("required").EnumerateArray().Select(field => field.GetString()).Order(StringComparer.Ordinal));
            var detail = ResponseSchema(root, write, status, "application/json").GetProperty("properties");
            var summary = Resolve(root, detail.GetProperty("job")).GetProperty("properties");
            Assert.Equal(new[] { "draft", "active", "completed", "cancelled" },
                summary.GetProperty("status").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal(RevisionString.Pattern, Resolve(root, summary.GetProperty("version")).GetProperty("pattern").GetString());
        }

        // Confirmed Q-04/Q-05 (ADR-022): public atomic activation endpoint is published with optional signOffReference.
        var activate = paths.GetProperty(jobs + "/{id}/activate").GetProperty("post");
        AssertAccess(activate, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
        Assert.Equal("ActivateJob", activate.GetProperty("operationId").GetString());
        Assert.Equal(new[] { PermissionKeys.JobsActivate, PermissionKeys.JobsRead, PermissionKeys.JobsReserve },
            SupplierPermissionKeys(activate).Order(StringComparer.Ordinal));
        var activateBody = Resolve(root, activate.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema"));
        Assert.False(activateBody.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "allocations", "expectedJobVersion", "expectedRequirementRevision", "reason" },
            activateBody.GetProperty("required").EnumerateArray().Select(f => f.GetString()).Order(StringComparer.Ordinal));
        Assert.True(activateBody.GetProperty("properties").TryGetProperty("signOffReference", out _));

        var preview = paths.GetProperty(jobs + "/{id}/allocation-plan").GetProperty("get");
        AssertAccess(preview, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal("PreviewJobAllocationPlan", preview.GetProperty("operationId").GetString());
        Assert.Equal(new[] { PermissionKeys.JobsRead, PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead },
            SupplierPermissionKeys(preview).Order(StringComparer.Ordinal));
        var previewBody = ResponseSchema(root, preview, "200", "application/json").GetProperty("properties");
        Assert.True(previewBody.TryGetProperty("activationEnabled", out _));
        Assert.True(previewBody.TryGetProperty("actorCanActivate", out _));
        Assert.True(previewBody.TryGetProperty("planEligible", out _));
        Assert.True(previewBody.TryGetProperty("canActivate", out _));

        var resRead = paths.GetProperty(jobs + "/{id}/reservations").GetProperty("get");
        AssertAccess(resRead, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal("GetJobReservations", resRead.GetProperty("operationId").GetString());
        Assert.Equal(new[] { PermissionKeys.JobsRead }, SupplierPermissionKeys(resRead));
        Assert.Equal(new[] { "direction", "id", "materialId", "onlyOutstanding", "page", "pageSize", "requirementId", "sort" },
            resRead.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order(StringComparer.Ordinal));

        var eventRead = paths.GetProperty(jobs + "/{id}/reservations/{reservationId}/events").GetProperty("get");
        AssertAccess(eventRead, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal("ListJobReservationEvents", eventRead.GetProperty("operationId").GetString());
        Assert.Equal(new[] { PermissionKeys.JobsRead }, SupplierPermissionKeys(eventRead));
        var eventItem = Resolve(root, ResponseSchema(root, eventRead, "200", "application/json")
            .GetProperty("properties").GetProperty("items").GetProperty("items")).GetProperty("properties");
        Assert.Equal(new[] { "allocated", "released", "consumed" },
            eventItem.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.True(eventItem.TryGetProperty("issueMovementId", out _));

        foreach (var (path, status, requiredFields, permissions, expectLocation) in new[]
        {
            (jobs + "/{id}/reservations", "201", new[] { "expectedApprovedRevision", "expectedJobVersion", "lines" },
                new[] { PermissionKeys.JobsRead, PermissionKeys.JobsReserve }, true),
            (jobs + "/{id}/reservations/release", "200", new[] { "expectedJobVersion", "lines", "reason" },
                new[] { PermissionKeys.JobsRead, PermissionKeys.JobsRelease }, false),
            (jobs + "/reservations/reallocate", "200",
                new[] { "destinationJobId", "expectedDestinationApprovedRevision", "expectedDestinationJobVersion", "expectedSourceJobVersion", "lines", "reason", "sourceJobId" },
                new[] { PermissionKeys.JobsRead, PermissionKeys.JobsRelease, PermissionKeys.JobsReserve }, false)
        })
        {
            var write = paths.GetProperty(path).GetProperty("post");
            AssertAccess(write, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
            Assert.Equal(permissions.Order(StringComparer.Ordinal), SupplierPermissionKeys(write).Order(StringComparer.Ordinal));
            Assert.Contains(write.GetProperty("parameters").EnumerateArray(), value =>
                value.GetProperty("name").GetString() == IdempotentOperationContract.KeyHeader && value.GetProperty("required").GetBoolean());
            var headers = write.GetProperty("responses").GetProperty(status).GetProperty("headers");
            Assert.True(headers.TryGetProperty(IdempotentOperationContract.ReplayHeader, out _));
            Assert.Equal(expectLocation, headers.TryGetProperty("Location", out _));
            var body = Resolve(root, write.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema"));
            Assert.False(body.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(requiredFields, body.GetProperty("required").EnumerateArray().Select(f => f.GetString()).Order(StringComparer.Ordinal));
        }
    }

    private static void AssertJobClosure(JsonElement root, JsonElement paths)
    {
        const string job = "/api/v1/jobs/{id}";
        var readiness = paths.GetProperty(job + "/readiness").GetProperty("get");
        Assert.Equal("GetJobReadiness", readiness.GetProperty("operationId").GetString());
        AssertAccess(readiness, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal([PermissionKeys.JobsRead], SupplierPermissionKeys(readiness));
        var state = ResponseSchema(root, readiness, "200", "application/json").GetProperty("properties");
        var line = Resolve(root, state.GetProperty("requirements").GetProperty("items")).GetProperty("properties");
        Assert.Equal(DecimalString.Pattern, Resolve(root, line.GetProperty("remainingIssueDemand")).GetProperty("pattern").GetString());
        Assert.Equal(RevisionString.Pattern, Resolve(root, state.GetProperty("jobVersion")).GetProperty("pattern").GetString());
        foreach (var (path, action) in new[] { ("/complete", "CompleteJob"), ("/cancel", "CancelJob") })
        {
            var command = paths.GetProperty(job + path).GetProperty("post");
            Assert.Equal(action, command.GetProperty("operationId").GetString());
            AssertAccess(command, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
            Assert.Equal(new[] { PermissionKeys.JobsClose, PermissionKeys.JobsRead }, SupplierPermissionKeys(command).Order(StringComparer.Ordinal));
            Assert.True(command.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("Idempotency-Replayed", out _));
            var input = Resolve(root, command.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema"));
            Assert.False(input.GetProperty("additionalProperties").GetBoolean());
            var properties = input.GetProperty("properties");
            Assert.Equal(path == "/complete", properties.TryGetProperty("supervisorConfirmation", out _));
            Assert.False(properties.TryGetProperty("exceptionApproved", out _));
            var result = ResponseSchema(root, command, "200", "application/json").GetProperty("properties");
            Assert.Equal("date-time", result.GetProperty("committedAt").GetProperty("format").GetString());
            Assert.True(result.TryGetProperty("releasedReservations", out _));
        }
    }

    private static void AssertStock(JsonElement root, JsonElement paths)
    {
        const string stock = "/api/v1/stock";
        var receipt = paths.GetProperty(stock + "/receipts").GetProperty("post");
        AssertAccess(receipt, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
        Assert.Equal(new[] { PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead, PermissionKeys.StockMovementsRead,
            PermissionKeys.StockReceiptPost }, SupplierPermissionKeys(receipt).Order(StringComparer.Ordinal));
        var headers = receipt.GetProperty("responses").GetProperty("201").GetProperty("headers");
        Assert.True(headers.TryGetProperty("Idempotency-Replayed", out _));
        Assert.True(headers.TryGetProperty("Location", out _));
        var request = Resolve(root, receipt.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema"));
        Assert.False(request.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "notes", "supplierId" }, request.GetProperty("anyOf").EnumerateArray()
            .Select(schema => Assert.Single(schema.GetProperty("required").EnumerateArray()).GetString()).Order(StringComparer.Ordinal));
        var lines = request.GetProperty("properties").GetProperty("lines");
        Assert.Equal(100, lines.GetProperty("maxItems").GetInt32());
        var line = Resolve(root, lines.GetProperty("items"));
        Assert.False(line.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(DecimalString.Pattern, Resolve(root, line.GetProperty("properties").GetProperty("quantity")).GetProperty("pattern").GetString());
        var response = ResponseSchema(root, receipt, "201", "application/json");
        var balance = Resolve(root, response.GetProperty("properties").GetProperty("balances").GetProperty("items")).GetProperty("properties");
        Assert.Equal(RevisionString.Pattern, Resolve(root, balance.GetProperty("physicalVersion")).GetProperty("pattern").GetString());
        Assert.Equal(new[] { "low", "normal", "unconfigured", "uninitialized" }, balance.GetProperty("lowStockStatus").GetProperty("enum")
            .EnumerateArray().Select(status => status.GetString()));

        var lookup = paths.GetProperty(stock + "/lookup").GetProperty("get");
        AssertAccess(lookup, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal("code", Assert.Single(lookup.GetProperty("parameters").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(new[] { "available", "code", "name", "unit" }, ResponseSchema(root, lookup, "200", "application/json")
            .GetProperty("properties").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        var issue = paths.GetProperty(stock + "/issues").GetProperty("post");
        AssertAccess(issue, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
        Assert.Equal("PostStockIssue", issue.GetProperty("operationId").GetString());
        Assert.Equal(new[] { PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead, PermissionKeys.StockIssuePost,
            PermissionKeys.StockMovementsRead }, SupplierPermissionKeys(issue).Order(StringComparer.Ordinal));
        var issueHeaders = issue.GetProperty("responses").GetProperty("201").GetProperty("headers");
        Assert.True(issueHeaders.TryGetProperty("Idempotency-Replayed", out _));
        Assert.True(issueHeaders.TryGetProperty("Location", out _));
        var issueRequest = Resolve(root, issue.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema"));
        Assert.False(issueRequest.GetProperty("additionalProperties").GetBoolean());
        var issueLine = Resolve(root, issueRequest.GetProperty("properties").GetProperty("lines").GetProperty("items"));
        Assert.False(issueLine.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "reserved", "unreservedJob", "unreservedNonJob" },
            issueLine.GetProperty("properties").GetProperty("kind").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));

        var postReturn = paths.GetProperty(stock + "/returns").GetProperty("post");
        AssertAccess(postReturn, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
        Assert.Equal("PostStockReturn", postReturn.GetProperty("operationId").GetString());
        Assert.Equal(new[] { PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead, PermissionKeys.StockMovementsRead,
            PermissionKeys.StockReturnPost }, SupplierPermissionKeys(postReturn).Order(StringComparer.Ordinal));
        var returnHeaders = postReturn.GetProperty("responses").GetProperty("201").GetProperty("headers");
        Assert.True(returnHeaders.TryGetProperty("Idempotency-Replayed", out _));
        Assert.True(returnHeaders.TryGetProperty("Location", out _));
        var returnRequest = Resolve(root, postReturn.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema"));
        Assert.False(returnRequest.GetProperty("additionalProperties").GetBoolean());
        var returnLine = Resolve(root, returnRequest.GetProperty("properties").GetProperty("lines").GetProperty("items"));
        Assert.False(returnLine.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "issueMovementId", "quantity", "reason" }, returnLine.GetProperty("properties")
            .EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(DecimalString.Pattern, Resolve(root, returnLine.GetProperty("properties").GetProperty("quantity"))
            .GetProperty("pattern").GetString());
        var returnResponse = ResponseSchema(root, postReturn, "201", "application/json").GetProperty("properties");
        Assert.Equal("date-time", returnResponse.GetProperty("committedAt").GetProperty("format").GetString());
        var committedLine = Resolve(root, returnResponse.GetProperty("lines").GetProperty("items")).GetProperty("properties");
        Assert.Equal(RevisionString.Pattern, Resolve(root, committedLine.GetProperty("positionVersion")).GetProperty("pattern").GetString());

        var dispositions = paths.GetProperty(stock + "/issues/{movementId}/dispositions").GetProperty("get");
        AssertAccess(dispositions, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal(new[] { PermissionKeys.StockMovementsRead }, SupplierPermissionKeys(dispositions));
        Assert.Equal(new[] { "movementId", "page", "pageSize" }, dispositions.GetProperty("parameters")
            .EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        var dispositionResponse = ResponseSchema(root, dispositions, "200", "application/json").GetProperty("properties");
        Assert.Equal(DecimalString.Pattern, Resolve(root, dispositionResponse.GetProperty("remainingDispositionCapacity"))
            .GetProperty("pattern").GetString());

        var movements = paths.GetProperty(stock + "/movements").GetProperty("get");
        Assert.Equal(new[] { PermissionKeys.StockMovementsRead }, SupplierPermissionKeys(movements));
        Assert.Equal(new[] { "direction", "from", "jobId", "materialId", "page", "pageSize", "search", "sort", "supplierId", "to", "type" },
            movements.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString())
                .Order(StringComparer.Ordinal));
    }

    private static void AssertSuppliers(JsonElement root, JsonElement paths)
    {
        const string path = "/api/v1/suppliers";
        var list = paths.GetProperty(path).GetProperty("get");
        var detail = paths.GetProperty(path + "/{id}").GetProperty("get");
        foreach (var read in new[] { list, detail })
        {
            AssertAccess(read, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
            Assert.Equal(new[] { PermissionKeys.SuppliersRead }, SupplierPermissionKeys(read));
        }
        Assert.Equal(new[] { "active", "direction", "page", "pageSize", "search", "sort" },
            list.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).Order());
        var pageSize = Assert.Single(list.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "pageSize").GetProperty("schema");
        Assert.Equal(1, pageSize.GetProperty("minimum").GetInt32());
        Assert.Equal(ListQuery.MaximumPageSize, pageSize.GetProperty("maximum").GetInt32());
        var page = ResponseSchema(root, list, "200", "application/json").GetProperty("properties");
        Assert.Contains("totalCount", page.EnumerateObject().Select(property => property.Name));
        var detailFields = ResponseSchema(root, detail, "200", "application/json").GetProperty("properties");
        Assert.Equal("string", Resolve(root, detailFields.GetProperty("version")).GetProperty("type").GetString());
        Assert.Equal("date-time", detailFields.GetProperty("updatedAt").GetProperty("format").GetString());
        foreach (var field in new[] { "contactName", "phone", "email", "notes" })
        {
            Assert.Contains(detailFields.GetProperty(field).GetProperty("type").EnumerateArray(), value => value.GetString() == "null");
        }
        Assert.False(detailFields.TryGetProperty("referenceKey", out _));

        foreach (var (route, method, success, required, permission) in new[]
        {
            (path, "post", "201", new[] { "code", "name" }, PermissionKeys.SuppliersCreate),
            (path + "/{id}", "put", "200", new[] { "code", "expectedVersion", "name" }, PermissionKeys.SuppliersUpdate),
            (path + "/{id}/archive", "post", "200", new[] { "expectedVersion", "reason" }, PermissionKeys.SuppliersArchive)
        })
        {
            var operation = paths.GetProperty(route).GetProperty(method);
            AssertAccess(operation, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
            Assert.Equal(new[] { permission, PermissionKeys.SuppliersRead, PermissionKeys.SuppliersUpdate }.Distinct().Order(),
                SupplierPermissionKeys(operation));
            Assert.Contains(operation.GetProperty("parameters").EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == IdempotentOperationContract.KeyHeader
                && parameter.GetProperty("required").GetBoolean());
            var replies = operation.GetProperty("responses");
            var headers = replies.GetProperty(success).GetProperty("headers");
            Assert.True(headers.TryGetProperty(IdempotentOperationContract.ReplayHeader, out _));
            Assert.Equal(success == "201", headers.TryGetProperty("Location", out _));
            Assert.True(replies.GetProperty("409").GetProperty("content").TryGetProperty("application/problem+json", out _));
            var request = Resolve(root, operation.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema"));
            Assert.False(request.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(required, request.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Order());
            var fields = request.GetProperty("properties");
            Assert.False(fields.TryGetProperty("address", out _));
            if (fields.TryGetProperty("expectedVersion", out var expected))
                Assert.Equal(RevisionString.Pattern, Resolve(root, expected).GetProperty("pattern").GetString());
        }
    }

    private static IEnumerable<string?> SupplierPermissionKeys(JsonElement operation)
    {
        var group = Assert.Single(operation.GetProperty("x-ims-authorization").GetProperty("permissionGroups").EnumerateArray());
        Assert.Equal("all", group.GetProperty("mode").GetString());
        return group.GetProperty("keys").EnumerateArray().Select(value => value.GetString()).Order();
    }

    private static void AssertOpening(JsonElement root, JsonElement paths)
    {
        var list = paths.GetProperty("/api/v1/opening/batches").GetProperty("get");
        var access = Assert.Single(list.GetProperty("x-ims-authorization").GetProperty("permissionGroups").EnumerateArray());
        Assert.Equal("any", access.GetProperty("mode").GetString());
        Assert.Equal(new[] { "opening.prepare", "opening.approve" }, access.GetProperty("keys").EnumerateArray().Select(item => item.GetString()));
        var approval = paths.GetProperty("/api/v1/opening/batches/{id}/approve").GetProperty("post");
        AssertAccess(approval, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
        Assert.Contains(approval.GetProperty("parameters").EnumerateArray(), header =>
            header.GetProperty("name").GetString() == IdempotentOperationContract.KeyHeader && header.GetProperty("required").GetBoolean());
        var request = Resolve(root, approval.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema"));
        Assert.False(request.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "expectedVersion", "reason", "signOffReference" },
            request.GetProperty("required").EnumerateArray().Select(item => item.GetString()).Order(StringComparer.Ordinal));

        var detailOperation = paths.GetProperty("/api/v1/opening/batches/{id}").GetProperty("get");
        var detail = ResponseSchema(root, detailOperation, "200", "application/json").GetProperty("properties");
        Assert.Equal(new[] { "draft", "pending", "posted", "rejected" },
            detail.GetProperty("status").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("date", detail.GetProperty("baselineDate").GetProperty("format").GetString());
        Assert.Equal("string", Resolve(root, detail.GetProperty("version")).GetProperty("type").GetString());
        var line = Resolve(root, detail.GetProperty("lines").GetProperty("items")).GetProperty("properties");
        Assert.Equal("string", Resolve(root, line.GetProperty("quantity")).GetProperty("type").GetString());
    }

    private static void AssertCatalogue(JsonElement root, JsonElement paths)
    {
        foreach (var catalogue in new[] { "/api/v1/materials", "/api/v1/categories", "/api/v1/units" })
        {
            var get = paths.GetProperty(catalogue).GetProperty("get");
            AssertAccess(get, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
            Assert.Contains(get.GetProperty("parameters").EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == "pageSize");
            var alternatives = ResponseSchema(root, get, "200", "application/json").GetProperty("anyOf").EnumerateArray();
            Assert.Equal(2, alternatives.Count());
            foreach (var alternative in alternatives)
            {
                Assert.True(Resolve(root, alternative).GetProperty("properties").TryGetProperty("items", out _));
            }

            foreach (var (path, method, success) in new[]
            {
                (catalogue, "post", "201"),
                (catalogue + "/{id}", "put", "200"),
                (catalogue + "/{id}/archive", "post", "200")
            })
            {
                var mutation = paths.GetProperty(path).GetProperty(method);
                AssertAccess(mutation, cookieRequired: true, csrfRequired: true, pendingPasswordChange: false);
                Assert.Contains(mutation.GetProperty("parameters").EnumerateArray(), parameter =>
                    parameter.GetProperty("name").GetString() == IdempotentOperationContract.KeyHeader
                    && parameter.GetProperty("required").GetBoolean());
                var headers = mutation.GetProperty("responses").GetProperty(success).GetProperty("headers");
                Assert.True(headers.TryGetProperty(IdempotentOperationContract.ReplayHeader, out _));
                Assert.Equal(success == "201", headers.TryGetProperty("Location", out _));
                Assert.True(mutation.GetProperty("responses").TryGetProperty("409", out _));
                Assert.True(mutation.GetProperty("responses").TryGetProperty("422", out _));
            }
        }

        var detail = paths.GetProperty("/api/v1/materials/{id}").GetProperty("get");
        var material = ResponseSchema(root, detail, "200", "application/json");
        var properties = material.GetProperty("properties");
        var version = Resolve(root, properties.GetProperty("version"));
        Assert.Equal(RevisionString.Pattern, version.GetProperty("pattern").GetString());
        var threshold = Resolve(root, properties.GetProperty("lowStockThreshold")).GetProperty("oneOf")
            .EnumerateArray().Select(schema => Resolve(root, schema)).ToArray();
        Assert.Equal(new[] { "null", "string" }, threshold.Select(schema => schema.GetProperty("type").GetString()).Order());
        Assert.Equal(DecimalString.Pattern, threshold.Single(schema => schema.GetProperty("type").GetString() == "string")
            .GetProperty("pattern").GetString());
        var lookup = paths.GetProperty("/api/v1/materials/lookup").GetProperty("get");
        AssertAccess(lookup, cookieRequired: true, csrfRequired: false, pendingPasswordChange: false);
        Assert.Equal(new[] { "code", "name", "unit" },
            ResponseSchema(root, lookup, "200", "application/json").GetProperty("properties").EnumerateObject()
                .Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DocumentsTypedScalarsAndExplicitPolicyGroupsOnIsolatedRoutes()
    {
        await using var host = new InventoryTestHost("Development", mapTestEndpoints: endpoints => endpoints
            .MapPost("/api/v1/test-contract", (ContractFixture body) => TypedResults.Ok(body))
            .WithName("SyntheticContractFixture").WithTags("Test")
            .RequirePermissions(PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead)
            .RequireAnyPermission(PermissionKeys.CatalogueConfigure, PermissionKeys.MaterialsUpdate)
            .WithMetadata(new IdempotentOperationContract()));
        using var client = host.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var root = document.RootElement;
        var operation = root.GetProperty("paths").GetProperty("/api/v1/test-contract").GetProperty("post");
        var groups = operation.GetProperty("x-ims-authorization").GetProperty("permissionGroups").EnumerateArray().ToArray();
        Assert.Equal(new[] { "all", "any" }, groups.Select(group => group.GetProperty("mode").GetString()));
        Assert.Contains(operation.GetProperty("parameters").EnumerateArray(), item =>
            item.GetProperty("name").GetString() == IdempotentOperationContract.KeyHeader
            && item.GetProperty("required").GetBoolean());
        Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("headers")
            .TryGetProperty(IdempotentOperationContract.ReplayHeader, out _));
        var fixture = ResponseSchema(root, operation, "200", "application/json").GetProperty("properties");
        var quantity = Resolve(root, fixture.GetProperty("quantity"));
        var revision = Resolve(root, fixture.GetProperty("expectedVersion"));
        Assert.Equal("string", quantity.GetProperty("type").GetString());
        Assert.Equal(DecimalString.Pattern, quantity.GetProperty("pattern").GetString());
        Assert.Equal("string", revision.GetProperty("type").GetString());
        Assert.Equal(RevisionString.Pattern, revision.GetProperty("pattern").GetString());
        Assert.Equal("date", fixture.GetProperty("businessDate").GetProperty("format").GetString());
        Assert.Equal("date-time", fixture.GetProperty("recordedAt").GetProperty("format").GetString());
        Assert.Equal(2, fixture.GetProperty("description").GetProperty("type").GetArrayLength());
        await ExportAsync("IMS_OPENAPI_FIXTURE_FILE", CanonicalBytes(root));
    }

    [Fact]
    public async Task CredentialDtoRejectsExtraOrMissingFieldsBeforeDatabaseAccess()
    {
        await using var host = new InventoryTestHost("Development");
        using var client = host.CreateClient();
        var token = await AuthenticationTests.GetCsrfAsync(client);
        foreach (var body in new object[]
        {
            new { username = "synthetic", password = "Synthetic!Temp1", actorId = Guid.NewGuid(), roles = new[] { "SYSTEM_ADMIN" } },
            new { username = "synthetic" },
            new { username = "synthetic", password = (string?)null }
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-Token", token);
            using var response = await client.SendAsync(request);
            var problem = await AuthenticationTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
            var error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
            Assert.Equal("body", error.GetProperty("path").GetString());
            Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
            Assert.DoesNotContain("Synthetic!Temp1", problem.GetRawText(), StringComparison.Ordinal);
        }
    }

    private static void AssertAccess(JsonElement operation, bool cookieRequired, bool csrfRequired, bool pendingPasswordChange)
    {
        var metadata = operation.GetProperty("x-ims-authorization");
        Assert.Equal(cookieRequired, metadata.GetProperty("cookieRequired").GetBoolean());
        Assert.Equal(csrfRequired, metadata.GetProperty("csrfRequired").GetBoolean());
        Assert.Equal(pendingPasswordChange, metadata.GetProperty("allowsPendingPasswordChange").GetBoolean());
        var security = operation.TryGetProperty("security", out var actual) ? actual.EnumerateArray().ToArray() : [];
        if (cookieRequired)
        {
            Assert.Empty(Assert.Single(security).GetProperty("staffCookie").EnumerateArray());
        }
        else
        {
            Assert.Empty(security);
        }

        var parameters = operation.TryGetProperty("parameters", out var declarations) ? declarations.EnumerateArray().ToArray() : [];
        Assert.Equal(csrfRequired, parameters.Any(item => item.GetProperty("name").GetString() == "X-CSRF-Token"
            && item.GetProperty("in").GetString() == "header" && item.GetProperty("required").GetBoolean()));
    }

    private static JsonElement ResponseSchema(JsonElement root, JsonElement operation, string status, string mediaType) =>
        Resolve(root, operation.GetProperty("responses").GetProperty(status).GetProperty("content").GetProperty(mediaType).GetProperty("schema"));

    private static JsonElement Resolve(JsonElement root, JsonElement schema) =>
        schema.TryGetProperty("$ref", out var reference)
            ? root.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
            : schema;

    private static async Task ExportAsync(string variable, byte[] bytes)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } output)
        {
            Assert.True(Path.IsPathFullyQualified(output));
            await File.WriteAllBytesAsync(output, bytes);
        }
    }

    private static byte[] CanonicalBytes(JsonElement source)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            WriteCanonical(writer, source);
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var element in value.EnumerateArray())
                {
                    WriteCanonical(writer, element);
                }
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    public sealed record ContractFixture([property: JsonRequired] DecimalString Quantity,
        [property: JsonRequired] RevisionString ExpectedVersion, DateOnly BusinessDate, DateTimeOffset RecordedAt, string? Description);
}
