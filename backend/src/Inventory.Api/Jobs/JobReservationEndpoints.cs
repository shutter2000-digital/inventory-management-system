using System.Text.Json.Nodes;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class JobReservationEndpoints
{
    private const int MaximumRequestBytes = 131_072;
    private static readonly string[] EventKinds = ["allocated", "released", "consumed"];
    private static readonly string[] MutationEventKinds = ["allocated", "released"];
    private static readonly string[] IneligibilityReasons = ["material_inactive", "opening_required"];
    private static readonly HashSet<string> ReservationSorts = new(StringComparer.Ordinal) { "createdAt" };
    private static readonly HashSet<string> EventSorts = new(StringComparer.Ordinal) { "recordedAt" };
    private static readonly Dictionary<string, Func<string, bool>> ReservationFilters = new(StringComparer.Ordinal)
    {
        ["requirementId"] = static value => BusinessMutationTransport.TryUuid(value, out _),
        ["materialId"] = static value => BusinessMutationTransport.TryUuid(value, out _),
        ["onlyOutstanding"] = static value => value is "true" or "false"
    };
    private static readonly Dictionary<string, Func<string, bool>> NoFilters = new(StringComparer.Ordinal);

    internal static void MapJobReservations(this RouteGroupBuilder jobs)
    {
        jobs.MapGet("/{id}/allocation-plan", PreviewAllocationPlanAsync)
            .WithName("PreviewJobAllocationPlan")
            .RequirePermissions(PermissionKeys.JobsRead, PermissionKeys.StockBalanceRead, PermissionKeys.MaterialsRead)
            .Produces<AllocationPlanDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                operation.Description = "Read-only initial allocation and shortage preview for a draft job. Does not reserve stock, create events, or activate the job. Reports global activationEnabled, actor-specific actorCanActivate, draft planEligible, and effective canActivate (activationEnabled && actorCanActivate && planEligible).";
                return Task.CompletedTask;
            });

        jobs.MapPost("/{id}/activate", ActivateAsync)
            .WithName(JobActivationCommands.ActionName)
            .RequirePermissions(PermissionKeys.JobsActivate, PermissionKeys.JobsReserve, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract())
            .Accepts<ActivateJobRequest>("application/json")
            .Produces<ActivateJobResultDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                operation.Description = "Atomically records authenticated digital BOM approval (with optional external signOffReference), reserves the full eligible available quantity min(required, available) per line (omitting zero-quantity rows), records shortages, and transitions a draft job to active. Self-prepared drafts are permitted (Q04-D2). Rejects stale stock versions or under-allocation with 409 job.staleAllocationPlan.";
                return Task.CompletedTask;
            });

        jobs.MapGet("/{id}/reservations", ReadReservationsAsync)
            .WithName("GetJobReservations")
            .RequirePermissions(PermissionKeys.JobsRead)
            .Produces<JobReservationsResponseDto>()
            .ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                DescribeReservationList(operation);
                operation.Description = "Return approved requirement commitment summaries and bounded reservation history for a job. Current free stock is returned as a separate indicator only when the caller holds standard stock balance scope.";
                return Task.CompletedTask;
            });

        jobs.MapGet("/{id}/reservations/{reservationId}/events", ReadReservationEventsAsync)
            .WithName("ListJobReservationEvents")
            .RequirePermissions(PermissionKeys.JobsRead)
            .Produces<PageResponse<ReservationEventDto>>()
            .ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                DescribePath(operation, "reservationId");
                DescribeEventList(operation);
                operation.Description = "Return bounded immutable allocation, release and consumption events for one reservation belonging to the specified job.";
                return Task.CompletedTask;
            });

        jobs.MapPost("/{id}/reservations", ReserveAsync)
            .WithName(JobReservationCommands.Reserve)
            .RequirePermissions(PermissionKeys.JobsReserve, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract())
            .Accepts<ReserveJobStockRequest>("application/json")
            .Produces<JobReservationOperationDto>(201)
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                operation.Description = "Atomically allocate exact available quantities to an active job's approved requirements without altering physical on-hand stock.";
                if (operation.Responses?["201"] is OpenApiResponse success)
                {
                    success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    success.Headers["Location"] = new OpenApiHeader
                    {
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                        Description = "Application-relative URL of the job's reservation list."
                    };
                }
                return Task.CompletedTask;
            });

        jobs.MapPost("/{id}/reservations/release", ReleaseAsync)
            .WithName(JobReservationCommands.Release)
            .RequirePermissions(PermissionKeys.JobsRelease, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract())
            .Accepts<ReleaseJobReservationRequest>("application/json")
            .Produces<JobReservationOperationDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                operation.Description = "Atomically release exact partial or complete remaining quantities from an active job's reservations with a required reason. Retained reservation rows keep zero remaining quantity as history.";
                return Task.CompletedTask;
            });

        jobs.MapPost("/reservations/reallocate", ReallocateAsync)
            .WithName(JobReservationCommands.Reallocate)
            .RequirePermissions(PermissionKeys.JobsRelease, PermissionKeys.JobsReserve, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract())
            .Accepts<ReallocateJobStockRequest>("application/json")
            .Produces<JobReallocationOperationDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Description = "Atomically release exact remaining reservations from one active source job and allocate the same materials to another active destination job under canonical UUID job and stock locks. Preserves total on-hand and reserved stock while advancing projection version once per affected material.";
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> PreviewAllocationPlanAsync(string id, StaffAuthorization authorization,
        IJobReservationStore store, CancellationToken ct)
    {
        if (InventoryReadVisibility.StockBalances(authorization.Actor) != InventoryReadScope.Standard)
            return ApiProblems.ForStatus(403);
        if (!BusinessMutationTransport.TryUuid(id, out var jobId))
            return BusinessMutationTransport.InvalidId();

        var actorCanActivate = JobActivationCommands.Action.Check(authorization.Actor) == AccessDecision.Allowed;
        var lookup = await store.ReadAllocationPlanAsync(jobId, actorCanActivate, ct);
        if (!lookup.Found)
            return ApiProblems.ForStatus(404);
        if (!lookup.IsDraft)
            return ApiProblems.Create(409, "job.draftRequired", "Initial allocation preview is only available for draft jobs.");
        return Results.Ok(AllocationPlanDto.From(lookup.Plan!));
    }

    private static async Task<IResult> ActivateAsync(HttpContext http, JobActivationCommands commands, CancellationToken ct)
    {
        var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<ActivateJobRequest>(
            http, create: false, MaximumRequestBytes, "job activation", ct);
        if (failure is not null) return failure;
        if (request!.Input is not { } input)
            return ApiProblems.InvalidRequest(new ApiFieldError("allocations", ApiErrorCodes.InvalidRequest,
                "Supply an allocation line object for each reviewed requirement."));

        var result = await commands.ActivateAsync(key, id, input, ct);
        return BusinessMutationTransport.Write(http, result,
            view => ActivateJobResultDto.From(view, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> ReadReservationsAsync(string id, HttpContext http, StaffAuthorization authorization,
        IJobReservationStore store, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var jobId))
            return BusinessMutationTransport.InvalidId();
        var query = http.Request.Query;
        if (!ListQuery.TryRead(query, ReservationSorts, ReservationFilters, out var list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (query.ContainsKey("search"))
            return ApiProblems.InvalidRequest(new ApiFieldError("search", ApiErrorCodes.InvalidRequest,
                "Use requirementId, materialId or onlyOutstanding filters."));

        Guid? requirementId = list!.Filters.TryGetValue("requirementId", out var reqValue) ? Guid.ParseExact(reqValue, "D") : null;
        Guid? materialId = list.Filters.TryGetValue("materialId", out var matValue) ? Guid.ParseExact(matValue, "D") : null;
        bool? onlyOutstanding = list.Filters.TryGetValue("onlyOutstanding", out var outValue) ? outValue == "true" : null;
        var descending = !query.ContainsKey("direction") || list.Direction == SortDirection.Descending;
        var discloseAvailability = InventoryReadVisibility.StockBalances(authorization.Actor) == InventoryReadScope.Standard;

        var page = await store.ReadJobReservationsAsync(jobId,
            new JobReservationsQuery(list.Offset, list.PageSize, requirementId, materialId, onlyOutstanding, descending),
            discloseAvailability, ct);
        return page is null ? ApiProblems.ForStatus(404)
            : Results.Ok(JobReservationsResponseDto.From(page, list.Page, list.PageSize));
    }

    private static async Task<IResult> ReadReservationEventsAsync(string id, string reservationId, HttpContext http,
        IJobReservationStore store, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var jobId))
            return BusinessMutationTransport.InvalidId();
        if (!BusinessMutationTransport.TryUuid(reservationId, out var resId))
            return ApiProblems.InvalidRequest(new ApiFieldError("reservationId", ApiErrorCodes.InvalidRequest,
                "Supply a nonempty reservation UUID."));
        var query = http.Request.Query;
        if (!ListQuery.TryRead(query, EventSorts, NoFilters, out var list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (query.ContainsKey("search"))
            return ApiProblems.InvalidRequest(new ApiFieldError("search", ApiErrorCodes.InvalidRequest,
                "Reservation event history does not accept a search parameter."));

        var descending = query.ContainsKey("direction") && list!.Direction == SortDirection.Descending;
        var page = await store.ReadReservationEventsAsync(jobId, resId, list!.Offset, list.PageSize, descending, ct);
        return page is null ? ApiProblems.ForStatus(404)
            : Results.Ok(new PageResponse<ReservationEventDto>(page.Items.Select(ReservationEventDto.From).ToArray(),
                list.Page, list.PageSize, page.TotalCount));
    }

    private static async Task<IResult> ReserveAsync(HttpContext http, JobReservationCommands commands, CancellationToken ct)
    {
        var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<ReserveJobStockRequest>(
            http, create: false, MaximumRequestBytes, "job reservation", ct);
        if (failure is not null) return failure;
        if (request!.Input is not { } input)
            return ApiProblems.InvalidRequest(new ApiFieldError("lines", ApiErrorCodes.InvalidRequest,
                "Supply a reservation line object for each row."));

        var result = await commands.ReserveAsync(key, id, input, ct);
        return BusinessMutationTransport.Write(http, result,
            view => JobReservationOperationDto.From(view, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> ReleaseAsync(HttpContext http, JobReservationCommands commands, CancellationToken ct)
    {
        var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<ReleaseJobReservationRequest>(
            http, create: false, MaximumRequestBytes, "reservation release", ct);
        if (failure is not null) return failure;
        if (request!.Input is not { } input)
            return ApiProblems.InvalidRequest(new ApiFieldError("lines", ApiErrorCodes.InvalidRequest,
                "Supply a release line object for each row."));

        var result = await commands.ReleaseAsync(key, id, input, ct);
        return BusinessMutationTransport.Write(http, result,
            view => JobReservationOperationDto.From(view, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> ReallocateAsync(HttpContext http, JobReservationCommands commands, CancellationToken ct)
    {
        var (_, key, request, failure) = await BusinessMutationTransport.ReadAsync<ReallocateJobStockRequest>(
            http, create: true, MaximumRequestBytes, "reservation reallocation", ct);
        if (failure is not null) return failure;
        if (request!.Input is not { } input)
            return ApiProblems.InvalidRequest(new ApiFieldError("lines", ApiErrorCodes.InvalidRequest,
                "Supply a reallocation line object for each row."));

        var result = await commands.ReallocateAsync(key, input, ct);
        return BusinessMutationTransport.Write(http, result,
            view => JobReallocationOperationDto.From(view, key, result.CommittedAt!.Value));
    }

    internal static OpenApiSchema EventKindSchema() => Choices(EventKinds);
    internal static OpenApiSchema MutationEventKindSchema() => Choices(MutationEventKinds);

    internal static OpenApiSchema NullableIneligibilitySchema() => new()
    {
        OneOf =
        [
            new OpenApiSchema { Type = JsonSchemaType.Null },
            Choices(IneligibilityReasons)
        ]
    };

    private static OpenApiSchema Choices(params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Enum = values.Select(value => (JsonNode)JsonValue.Create(value)).ToList()
    };

    private static void DescribePath(OpenApiOperation operation, string name)
    {
        var schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
        operation.Parameters ??= [];
        if (operation.Parameters.FirstOrDefault(parameter => parameter.In == ParameterLocation.Path && parameter.Name == name)
            is OpenApiParameter path)
            path.Schema = schema;
        else
            operation.Parameters.Add(new OpenApiParameter { In = ParameterLocation.Path, Name = name, Required = true, Schema = schema });
    }

    private static void DescribeReservationList(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(Query("page", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Default = JsonValue.Create(1) },
            "Positive page with an offset of at most 100,000."));
        operation.Parameters.Add(Query("pageSize", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100",
            Default = JsonValue.Create(ListQuery.DefaultPageSize) }, "Page size from 1 to 100."));
        operation.Parameters.Add(Query("requirementId", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
            "Optional stable requirement UUID filter."));
        operation.Parameters.Add(Query("materialId", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
            "Optional material UUID filter."));
        operation.Parameters.Add(Query("onlyOutstanding", Choices("true", "false"),
            "Filter by whether remaining quantity is positive."));
        operation.Parameters.Add(Query("sort", Choices("createdAt"), "Defaults to createdAt."));
        operation.Parameters.Add(Query("direction", Choices("asc", "desc"),
            "Defaults to descending on creation timestamp and UUID."));
    }

    private static void DescribeEventList(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(Query("page", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Default = JsonValue.Create(1) },
            "Positive page with an offset of at most 100,000."));
        operation.Parameters.Add(Query("pageSize", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100",
            Default = JsonValue.Create(ListQuery.DefaultPageSize) }, "Page size from 1 to 100."));
        operation.Parameters.Add(Query("sort", Choices("recordedAt"), "Defaults to recordedAt."));
        operation.Parameters.Add(Query("direction", Choices("asc", "desc"),
            "Defaults to ascending on recorded time, operation event sequence and UUID."));
    }

    private static OpenApiParameter Query(string name, OpenApiSchema schema, string description) =>
        new() { In = ParameterLocation.Query, Name = name, Schema = schema, Description = description };
}
