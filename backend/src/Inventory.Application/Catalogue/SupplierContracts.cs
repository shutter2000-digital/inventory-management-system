using Inventory.Domain.Catalogue;

namespace Inventory.Application.Catalogue;

public sealed record SupplierInput(string Code, string Name, SupplierDetails Details);

public sealed record SupplierView(Guid Id, string Code, string Name, string? ContactName, string? Phone, string? Email,
    string? Notes, bool Active, long Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal static SupplierView From(Supplier supplier) => new(supplier.Id, supplier.Code, supplier.Name, supplier.ContactName,
        supplier.Phone, supplier.Email, supplier.Notes, supplier.IsActive, supplier.Version, supplier.CreatedAt, supplier.UpdatedAt);
}

public interface ISupplierCatalogue
{
    Task<CataloguePage<SupplierView>> SuppliersAsync(CatalogueQuery query, bool includeDetails, CancellationToken ct);
    Task<SupplierView?> SupplierAsync(Guid id, bool includeDetails, CancellationToken ct);
    Task<Supplier?> LockSupplierAsync(Guid id, CancellationToken ct);
    void Add(Supplier supplier);
}
