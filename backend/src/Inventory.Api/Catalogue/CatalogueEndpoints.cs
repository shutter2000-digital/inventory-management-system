using System.Text.Json;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Catalogue;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Microsoft.AspNetCore.Http.Features;

namespace Inventory.Api.Catalogue;

internal static class CatalogueEndpoints
{
    internal static void MapCatalogue(this RouteGroupBuilder api)
    {
        var materials = api.MapGroup("/materials").WithTags("Materials");
        var categories = api.MapGroup("/categories").WithTags("Material categories");
        var units = api.MapGroup("/units").WithTags("Units of measure");

        materials.MapGet("", ListMaterialsAsync).WithName("ListMaterials").RequirePermissions(PermissionKeys.MaterialsRead)
            .DescribeCatalogueList<MaterialDto, OperationalMaterialLookup>(CatalogueListScope.Materials);
        materials.MapGet("/{id}", GetMaterialAsync).WithName("GetMaterial").RequirePermissions(PermissionKeys.MaterialsRead)
            .DescribeCatalogueDetail<MaterialDto>();
        materials.MapGet("/lookup", LookupMaterialAsync).WithName("LookupMaterialByCode").RequirePermissions(PermissionKeys.MaterialsRead)
            .DescribeCatalogueLookup();

        categories.MapGet("", ListCategoriesAsync).WithName("ListMaterialCategories")
            .RequireAnyPermission(PermissionKeys.MaterialsRead, PermissionKeys.CatalogueConfigure)
            .DescribeCatalogueList<MaterialCategoryDto, CategoryOption>(CatalogueListScope.Options);
        categories.MapGet("/{id}", GetCategoryAsync).WithName("GetMaterialCategory")
            .RequireAnyPermission(PermissionKeys.MaterialsRead, PermissionKeys.CatalogueConfigure)
            .DescribeCatalogueDetail<MaterialCategoryDto>();
        units.MapGet("", ListUnitsAsync).WithName("ListUnitsOfMeasure")
            .RequireAnyPermission(PermissionKeys.MaterialsRead, PermissionKeys.CatalogueConfigure)
            .DescribeCatalogueList<UnitOfMeasureDto, UnitOption>(CatalogueListScope.Options);
        units.MapGet("/{id}", GetUnitAsync).WithName("GetUnitOfMeasure")
            .RequireAnyPermission(PermissionKeys.MaterialsRead, PermissionKeys.CatalogueConfigure)
            .DescribeCatalogueDetail<UnitOfMeasureDto>();

        Mutation<MaterialCreateRequest, MaterialView, MaterialDto>(materials, "", HttpMethods.Post, CatalogueCommands.CreateMaterial,
            PermissionKeys.MaterialsCreate, (commands, key, id, request, ct) => commands.CreateMaterialAsync(key, request.Input, ct), MaterialDto.From);
        Mutation<MaterialUpdateRequest, MaterialView, MaterialDto>(materials, "/{id}", HttpMethods.Put, CatalogueCommands.UpdateMaterial,
            PermissionKeys.MaterialsUpdate, (commands, key, id, request, ct) => commands.UpdateMaterialAsync(key, id, request.ExpectedVersion.Value, request.Input, ct), MaterialDto.From);
        Mutation<CatalogueArchiveRequest, MaterialView, MaterialDto>(materials, "/{id}/archive", HttpMethods.Post, CatalogueCommands.ArchiveMaterial,
            PermissionKeys.MaterialsArchive, (commands, key, id, request, ct) => commands.ArchiveMaterialAsync(key, id, request.Input, ct), MaterialDto.From);

        Mutation<CategoryCreateRequest, CategoryView, MaterialCategoryDto>(categories, "", HttpMethods.Post, CatalogueCommands.CreateCategory,
            PermissionKeys.CatalogueConfigure, (commands, key, id, request, ct) => commands.CreateCategoryAsync(key, request.Input, ct), MaterialCategoryDto.From);
        Mutation<CategoryUpdateRequest, CategoryView, MaterialCategoryDto>(categories, "/{id}", HttpMethods.Put, CatalogueCommands.UpdateCategory,
            PermissionKeys.CatalogueConfigure, (commands, key, id, request, ct) => commands.UpdateCategoryAsync(key, id, request.ExpectedVersion.Value, request.Input, ct), MaterialCategoryDto.From);
        Mutation<CatalogueArchiveRequest, CategoryView, MaterialCategoryDto>(categories, "/{id}/archive", HttpMethods.Post, CatalogueCommands.ArchiveCategory,
            PermissionKeys.CatalogueConfigure, (commands, key, id, request, ct) => commands.ArchiveCategoryAsync(key, id, request.Input, ct), MaterialCategoryDto.From);

        Mutation<UnitCreateRequest, UnitView, UnitOfMeasureDto>(units, "", HttpMethods.Post, CatalogueCommands.CreateUnit,
            PermissionKeys.CatalogueConfigure, (commands, key, id, request, ct) => commands.CreateUnitAsync(key, request.Input, ct), UnitOfMeasureDto.From);
        Mutation<UnitUpdateRequest, UnitView, UnitOfMeasureDto>(units, "/{id}", HttpMethods.Put, CatalogueCommands.UpdateUnit,
            PermissionKeys.CatalogueConfigure, (commands, key, id, request, ct) => commands.UpdateUnitAsync(key, id, request.ExpectedVersion.Value, request.Input, ct), UnitOfMeasureDto.From);
        Mutation<CatalogueArchiveRequest, UnitView, UnitOfMeasureDto>(units, "/{id}/archive", HttpMethods.Post, CatalogueCommands.ArchiveUnit,
            PermissionKeys.CatalogueConfigure, (commands, key, id, request, ct) => commands.ArchiveUnitAsync(key, id, request.Input, ct), UnitOfMeasureDto.From);
    }

    private static async Task<IResult> ListMaterialsAsync(HttpContext http, ICatalogueReader reader, StaffAuthorization auth, CancellationToken ct)
    {
        var scope = InventoryReadVisibility.Materials(auth.Actor);
        if (scope == InventoryReadScope.None) return DeniedRead(auth);
        if (!CatalogueQueries.TryRead(http.Request.Query, scope == InventoryReadScope.Standard ? CatalogueListScope.Materials : CatalogueListScope.Lookup,
            out var list, out var query, out var failure)) return failure!;
        return scope == InventoryReadScope.Standard
            ? Page(await reader.MaterialsAsync(query!, ct), list!, MaterialDto.From)
            : Page(await reader.LookupMaterialsAsync(query!, ct), list!, static row => row);
    }

    private static async Task<IResult> GetMaterialAsync(string id, ICatalogueReader reader, StaffAuthorization auth, CancellationToken ct)
    {
        var scope = InventoryReadVisibility.Materials(auth.Actor);
        if (scope == InventoryReadScope.None) return DeniedRead(auth);
        if (scope != InventoryReadScope.Standard) return ApiProblems.ForStatus(404);
        if (!TryUuid(id, out var key)) return InvalidId();
        return await reader.MaterialAsync(key, ct) is { } row ? Results.Ok(MaterialDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> LookupMaterialAsync(HttpContext http, ICatalogueReader reader, StaffAuthorization auth, CancellationToken ct)
    {
        if (InventoryReadVisibility.Materials(auth.Actor) == InventoryReadScope.None) return DeniedRead(auth);
        var query = http.Request.Query;
        var codes = query["code"];
        if (query.Count != 1 || codes.Count != 1 || !CatalogueText.TryCreate(codes[0], CatalogueText.CodeLength, out var normalized))
            return ApiProblems.InvalidRequest(new ApiFieldError("code", ApiErrorCodes.InvalidRequest, "Supply a supported material code."));
        return await reader.LookupMaterialAsync(normalized.Key, ct) is { } row ? Results.Ok(row) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> ListCategoriesAsync(HttpContext http, ICatalogueReader reader,
        StaffAuthorization auth, CancellationToken ct)
    {
        var scope = OptionScope(auth);
        if (scope == InventoryReadScope.None) return DeniedRead(auth, options: true);
        if (!CatalogueQueries.TryRead(http.Request.Query, scope == InventoryReadScope.Standard ? CatalogueListScope.Options : CatalogueListScope.Lookup,
            out var list, out var query, out var failure)) return failure!;
        return scope == InventoryReadScope.Standard
            ? Page(await reader.CategoriesAsync(query!, ct), list!, MaterialCategoryDto.From)
            : Page(await reader.CategoryOptionsAsync(query!, ct), list!, static row => row);
    }

    private static async Task<IResult> GetCategoryAsync(string id, ICatalogueReader reader, StaffAuthorization auth, CancellationToken ct)
    {
        var scope = OptionScope(auth);
        if (scope == InventoryReadScope.None) return DeniedRead(auth, options: true);
        if (scope != InventoryReadScope.Standard) return ApiProblems.ForStatus(404);
        if (!TryUuid(id, out var key)) return InvalidId();
        return await reader.CategoryAsync(key, ct) is { } row ? Results.Ok(MaterialCategoryDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> ListUnitsAsync(HttpContext http, ICatalogueReader reader, StaffAuthorization auth, CancellationToken ct)
    {
        var scope = OptionScope(auth);
        if (scope == InventoryReadScope.None) return DeniedRead(auth, options: true);
        if (!CatalogueQueries.TryRead(http.Request.Query, scope == InventoryReadScope.Standard ? CatalogueListScope.Options : CatalogueListScope.UnitLookup,
            out var list, out var query, out var failure)) return failure!;
        return scope == InventoryReadScope.Standard
            ? Page(await reader.UnitsAsync(query!, ct), list!, UnitOfMeasureDto.From)
            : Page(await reader.UnitOptionsAsync(query!, ct), list!, static row => row);
    }

    private static async Task<IResult> GetUnitAsync(string id, ICatalogueReader reader, StaffAuthorization auth, CancellationToken ct)
    {
        var scope = OptionScope(auth);
        if (scope == InventoryReadScope.None) return DeniedRead(auth, options: true);
        if (scope != InventoryReadScope.Standard) return ApiProblems.ForStatus(404);
        if (!TryUuid(id, out var key)) return InvalidId();
        return await reader.UnitAsync(key, ct) is { } row ? Results.Ok(UnitOfMeasureDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static InventoryReadScope OptionScope(StaffAuthorization auth) => auth.HasPermission(PermissionKeys.CatalogueConfigure)
        ? InventoryReadScope.Standard : InventoryReadVisibility.Materials(auth.Actor);

    private static IResult DeniedRead(StaffAuthorization auth, bool options = false)
    {
        var decision = options ? auth.RequireAny(PermissionKeys.MaterialsRead, PermissionKeys.CatalogueConfigure)
            : auth.RequireAll(PermissionKeys.MaterialsRead);
        return AuthorizationProblems.Denied(decision == AccessDecision.Allowed ? AccessDecision.Forbidden : decision);
    }

    private static IResult Page<TView, TDto>(CataloguePage<TView> page, ListQuery query, Func<TView, TDto> project) =>
        Results.Ok(new PageResponse<TDto>(page.Items.Select(project).ToArray(), query.Page, query.PageSize, page.TotalCount));

    private static void Mutation<TRequest, TView, TDto>(RouteGroupBuilder group, string path, string method, string operation,
        string permission, Func<CatalogueCommands, Guid, Guid, TRequest, CancellationToken, Task<BusinessResult<TView>>> execute,
        Func<TView, TDto> project) where TRequest : class
    {
        var created = path.Length == 0;
        group.MapMethods(path, [method], async (HttpContext http, CatalogueCommands commands, CancellationToken ct) =>
            {
                var id = Guid.Empty;
                if (!created && !TryUuid(http.Request.RouteValues["id"] as string, out id)) return InvalidId();
                var keys = http.Request.Headers[IdempotentOperationContract.KeyHeader];
                if (keys.Count == 0)
                    return ApiProblems.Create(400, ApiErrorCodes.OperationKeyRequired, "Supply an Idempotency-Key header.");
                if (keys.Count != 1 || !TryUuid(keys[0], out var key))
                    return ApiProblems.Create(400, ApiErrorCodes.InvalidOperationKey, "Supply one nonempty operation UUID.");
                var (request, failure) = await ReadRequestAsync<TRequest>(http, ct);
                if (failure is not null) return failure;
                var result = await execute(commands, key, id, request!, ct);
                if (result.Failure is { } error)
                {
                    return ApiProblems.Create(error.Status, error.Code, error.Title,
                        errors: error.Field is null ? null : [new ApiFieldError(error.Field, error.Code, error.Title)]);
                }
                var outcome = result.Outcome!;
                if (result.Replayed) http.Response.Headers[IdempotentOperationContract.ReplayHeader] = "true";
                return outcome.Status == 201 ? Results.Created(outcome.Location!, project(outcome.Body)) : Results.Ok(project(outcome.Body));
            })
            .WithName(operation).RequirePermissions(permission)
            .WithMetadata(new IdempotentOperationContract())
            .Accepts<TRequest>("application/json").Produces<TDto>(created ? 201 : 200)
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .DescribeCatalogueMutation(created);
    }

    private const int MaximumRequestBytes = 24_576;

    private static async Task<(T? Value, IResult? Failure)> ReadRequestAsync<T>(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasJsonContentType())
            return (default, ApiProblems.Create(415, "request.unsupportedMediaType", "Send a JSON request body."));
        if (http.Request.ContentLength > MaximumRequestBytes)
            return (default, ApiProblems.Create(413, "request.tooLarge", "The catalogue request is too large."));
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit
            && (limit.MaxRequestBodySize is null || limit.MaxRequestBodySize > MaximumRequestBytes))
        {
            limit.MaxRequestBodySize = MaximumRequestBytes;
        }
        try
        {
            var json = await http.Request.ReadFromJsonAsync<T>(ct);
            if (json is not null) return (json, null);
        }
        catch (JsonException)
        {
            // Treat malformed bodies and unknown fields like all other invalid request shapes.
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413)
        {
            return (default, ApiProblems.Create(413, "request.tooLarge", "The catalogue request is too large."));
        }
        return (default, ApiProblems.InvalidRequest(new ApiFieldError("body", ApiErrorCodes.InvalidRequest, "Supply the documented catalogue fields.")));
    }

    internal static bool TryUuid(string? text, out Guid id)
    {
        id = Guid.Empty;
        return text?.Length == 36 && Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
    }

    private static IResult InvalidId() =>
        ApiProblems.InvalidRequest(new ApiFieldError("id", ApiErrorCodes.InvalidRequest, "Supply a nonempty resource UUID."));
}
