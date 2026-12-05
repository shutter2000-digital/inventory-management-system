namespace Inventory.Domain.Catalogue;

public sealed class Supplier : CatalogueEntry
{
    public const int ReferenceLength = 128;
    public const int PhoneLength = 64;
    public const int EmailLength = 254;

    private Supplier() { }

    public Supplier(Guid id, CatalogueText code, CatalogueText name, SupplierDetails details,
        Guid actor, DateTimeOffset now) : base(id, code, name, actor, now) => Apply(details);

    public string? ContactName { get; private set; }
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public string? Notes { get; private set; }

    public void Edit(CatalogueText code, CatalogueText name, SupplierDetails details, Guid actor, DateTimeOffset now)
    {
        EditLabel(code, name, actor, now);
        Apply(details);
    }

    private void Apply(SupplierDetails details)
    {
        ContactName = details.ContactName;
        Phone = details.Phone;
        Email = details.Email;
        Notes = details.Notes;
    }
}

public sealed record SupplierDetails(string? ContactName, string? Phone, string? Email, string? Notes);
