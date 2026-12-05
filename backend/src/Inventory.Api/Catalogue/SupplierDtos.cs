using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Catalogue;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Catalogue;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SupplierCreateRequest(
    [property: JsonRequired, StringLength(Supplier.ReferenceLength, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(CatalogueText.NameLength, MinimumLength = 1)] string Name,
    [property: StringLength(CatalogueText.NameLength)] string? ContactName = null,
    [property: StringLength(Supplier.PhoneLength)] string? Phone = null,
    [property: StringLength(Supplier.EmailLength)] string? Email = null,
    [property: StringLength(CatalogueText.NotesLength)] string? Notes = null)
{
    internal SupplierInput Input => new(Code, Name, new SupplierDetails(ContactName, Phone, Email, Notes));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SupplierUpdateRequest(
    [property: JsonRequired, StringLength(Supplier.ReferenceLength, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(CatalogueText.NameLength, MinimumLength = 1)] string Name,
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: StringLength(CatalogueText.NameLength)] string? ContactName = null,
    [property: StringLength(Supplier.PhoneLength)] string? Phone = null,
    [property: StringLength(Supplier.EmailLength)] string? Email = null,
    [property: StringLength(CatalogueText.NotesLength)] string? Notes = null)
{
    internal SupplierInput Input => new(Code, Name, new SupplierDetails(ContactName, Phone, Email, Notes));
}

internal sealed record SupplierDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string? ContactName,
    [property: JsonRequired] string? Phone,
    [property: JsonRequired] string? Email,
    [property: JsonRequired] string? Notes,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DateTime CreatedAt,
    [property: JsonRequired] DateTime UpdatedAt)
{
    internal static SupplierDto From(SupplierView row) => new(row.Id, row.Code, row.Name, row.ContactName, row.Phone,
        row.Email, row.Notes, row.Active, new RevisionString(row.Version), row.CreatedAt.UtcDateTime, row.UpdatedAt.UtcDateTime);
}
