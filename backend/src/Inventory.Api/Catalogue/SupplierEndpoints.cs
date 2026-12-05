using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Catalogue;
using Inventory.Application.Transactions;

namespace Inventory.Api.Catalogue;

internal static class SupplierEndpoints
{
    private const string DetailScope = "Contact details and notes are null unless the account has suppliers.update as well as suppliers.read.";

    internal static void MapSuppliers(this RouteGroupBuilder api)
    {
        var suppliers = api.MapGroup("/suppliers").WithTags("Suppliers");
        suppliers.MapGet("", ListAsync).WithName("ListSuppliers").RequirePermissions(PermissionKeys.SuppliersRead)
            .DescribeSupplierList().WithDescription(DetailScope);
        suppliers.MapGet("/{id}", GetAsync).WithName("GetSupplier").RequirePermissions(PermissionKeys.SuppliersRead)
            .DescribeCatalogueDetail<SupplierDto>().WithDescription(DetailScope);

        Mutation<SupplierCreateRequest>(suppliers, "", HttpMethods.Post, SupplierCommands.Create, PermissionKeys.SuppliersCreate,
            (commands, key, _, request, ct) => commands.CreateAsync(key, request.Input, ct));
        Mutation<SupplierUpdateRequest>(suppliers, "/{id}", HttpMethods.Put, SupplierCommands.Update, PermissionKeys.SuppliersUpdate,
            (commands, key, id, request, ct) => commands.UpdateAsync(key, id, request.ExpectedVersion.Value, request.Input, ct))
            .WithDescription("Replaces supplier metadata. Omit an optional field or use null to clear it.");
        Mutation<CatalogueArchiveRequest>(suppliers, "/{id}/archive", HttpMethods.Post, SupplierCommands.Archive, PermissionKeys.SuppliersArchive,
            (commands, key, id, request, ct) => commands.ArchiveAsync(key, id, request.Input, ct));
    }

    private static async Task<IResult> ListAsync(HttpContext http, ISupplierCatalogue suppliers, StaffAuthorization authorization,
        CancellationToken ct)
    {
        var access = authorization.RequireAll(PermissionKeys.SuppliersRead);
        if (access != AccessDecision.Allowed) return AuthorizationProblems.Denied(access);
        if (!CatalogueQueries.TryRead(http.Request.Query, CatalogueListScope.Options, out var page, out var query, out var failure))
            return failure!;

        var result = await suppliers.SuppliersAsync(query!, InventoryReadVisibility.SupplierDetails(authorization.Actor), ct);
        return Results.Ok(new PageResponse<SupplierDto>(result.Items.Select(SupplierDto.From).ToArray(),
            page!.Page, page.PageSize, result.TotalCount));
    }

    private static async Task<IResult> GetAsync(string id, ISupplierCatalogue suppliers, StaffAuthorization authorization,
        CancellationToken ct)
    {
        var access = authorization.RequireAll(PermissionKeys.SuppliersRead);
        if (access != AccessDecision.Allowed) return AuthorizationProblems.Denied(access);
        if (!BusinessMutationTransport.TryUuid(id, out var supplierId)) return BusinessMutationTransport.InvalidId();

        var row = await suppliers.SupplierAsync(supplierId, InventoryReadVisibility.SupplierDetails(authorization.Actor), ct);
        return row is null ? ApiProblems.ForStatus(404) : Results.Ok(SupplierDto.From(row));
    }

    private static RouteHandlerBuilder Mutation<TRequest>(RouteGroupBuilder group, string path, string method, string action,
        string permission, Func<SupplierCommands, Guid, Guid, TRequest, CancellationToken, Task<BusinessResult<SupplierView>>> execute)
        where TRequest : class
    {
        var create = path.Length == 0;
        string[] permissions = [permission, PermissionKeys.SuppliersRead, PermissionKeys.SuppliersUpdate];
        return group.MapMethods(path, [method], async (HttpContext http, SupplierCommands commands, CancellationToken ct) =>
            {
                var (id, key, request, failure) =
                    await BusinessMutationTransport.ReadAsync<TRequest>(http, create, 24_576, "supplier", ct);
                if (failure is not null) return failure;
                var result = await execute(commands, key, id, request!, ct);
                return BusinessMutationTransport.Write(http, result, SupplierDto.From);
            })
            .WithName(action).RequirePermissions(permissions.Distinct(StringComparer.Ordinal).ToArray())
            .WithMetadata(new IdempotentOperationContract())
            .Accepts<TRequest>("application/json").Produces<SupplierDto>(create ? 201 : 200)
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .DescribeCatalogueMutation(create);
    }
}
