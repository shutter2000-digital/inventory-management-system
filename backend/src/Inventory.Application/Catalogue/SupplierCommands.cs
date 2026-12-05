using System.Net.Mail;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Application.Catalogue;

public sealed class SupplierCommands(ISupplierCatalogue suppliers, IBusinessOperations operations)
{
    public const string Create = "CreateSupplier";
    public const string Update = "UpdateSupplier";
    public const string Archive = "ArchiveSupplier";
    public const string Target = "supplier";

    public Task<BusinessResult<SupplierView>> CreateAsync(Guid key, SupplierInput input, CancellationToken ct) =>
        SaveAsync(key, null, null, input, ct);

    public Task<BusinessResult<SupplierView>> UpdateAsync(Guid key, Guid id, long expectedVersion, SupplierInput input,
        CancellationToken ct) => SaveAsync(key, id, expectedVersion, input, ct);

    private Task<BusinessResult<SupplierView>> SaveAsync(Guid key, Guid? id, long? expectedVersion, SupplierInput input,
        CancellationToken ct)
    {
        if (!CatalogueText.TryCreate(input.Code, Supplier.ReferenceLength, out var code))
            return Rejected("code", "Enter a supplier code of at most 128 characters.");
        if (!CatalogueText.TryCreate(input.Name, CatalogueText.NameLength, out var name))
            return Rejected("name", "Enter a supplier name of at most 200 characters.");

        var details = new SupplierDetails(Optional(input.Details.ContactName), Optional(input.Details.Phone),
            Optional(input.Details.Email), Optional(input.Details.Notes));
        if (ValidateDetails(details) is { } invalid)
            return Task.FromResult(BusinessResult<SupplierView>.Reject(invalid));

        var operation = new BusinessOperation(key, id is null ? Create : Update, id);
        var payload = new { code = code.Display, name = name.Display, details, expectedVersion };
        return operations.ExecuteAsync(operation, payload, async (transaction, token) =>
        {
            var (_, actor, now) = transaction;
            if (id is not Guid supplierId)
            {
                var created = new Supplier(Guid.NewGuid(), code, name, details, actor.UserId, now);
                suppliers.Add(created);
                var view = SupplierView.From(created);
                return BusinessResult<SupplierView>.Change(view, new BusinessAudit(Target, view.Id, null, AuditSnapshot.From(view)),
                    $"/api/v1/suppliers/{view.Id:D}");
            }

            var supplier = await suppliers.LockSupplierAsync(supplierId, token);
            if (CatalogueCommands.CheckEditable(supplier, expectedVersion!.Value) is { } conflict)
                return BusinessResult<SupplierView>.Reject(conflict);

            var before = SupplierView.From(supplier!);
            supplier!.Edit(code, name, details, actor.UserId, now);
            var after = SupplierView.From(supplier);
            var audit = new BusinessAudit(Target, after.Id, AuditSnapshot.From(before),
                AuditSnapshot.From(after, ChangedFields(before, after).ToArray()));
            return BusinessResult<SupplierView>.Change(after, audit);
        }, ct);
    }

    public Task<BusinessResult<SupplierView>> ArchiveAsync(Guid key, Guid id, ArchiveInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
            return Rejected("reason", "Enter an archive reason of at most 1000 characters.");

        var reason = input.Reason.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, Archive, id), new { input.ExpectedVersion, reason },
            async (transaction, token) =>
            {
                var supplier = await suppliers.LockSupplierAsync(id, token);
                if (CatalogueCommands.CheckEditable(supplier, input.ExpectedVersion) is { } conflict)
                    return BusinessResult<SupplierView>.Reject(conflict);

                var before = SupplierView.From(supplier!);
                supplier!.Archive(transaction.Actor.UserId, transaction.RecordedAt);
                var after = SupplierView.From(supplier);
                return BusinessResult<SupplierView>.Change(after,
                    new BusinessAudit(Target, id, AuditSnapshot.From(before), AuditSnapshot.From(after), reason));
            }, ct);
    }

    private static BusinessFailure? ValidateDetails(SupplierDetails details)
    {
        if (!ValidContactText(details.ContactName, CatalogueText.NameLength))
            return BusinessFailure.Invalid("contactName", "Enter a contact name of at most 200 characters on one line.");
        if (!ValidContactText(details.Phone, Supplier.PhoneLength) ||
            (details.Phone is { } phone && !phone.Any(char.IsAsciiDigit)))
            return BusinessFailure.Invalid("phone", "Enter a phone number of at most 64 characters containing a digit.");
        if (!ValidContactText(details.Email, Supplier.EmailLength) ||
            (details.Email is { } email && (!MailAddress.TryCreate(email, out var address) || address.Address != email)))
            return BusinessFailure.Invalid("email", "Enter one email address of at most 254 characters.");
        return CatalogueText.ValidText(details.Notes, CatalogueText.NotesLength)
            ? null : BusinessFailure.Invalid("notes", "Use at most 1000 characters.");
    }

    private static bool ValidContactText(string? value, int length) =>
        CatalogueText.ValidText(value, length) && (value is null || !value.Any(char.IsControl));

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Task<BusinessResult<SupplierView>> Rejected(string field, string message) =>
        Task.FromResult(BusinessResult<SupplierView>.Reject(BusinessFailure.Invalid(field, message)));

    private static IEnumerable<string> ChangedFields(SupplierView before, SupplierView after)
    {
        if (before.Code != after.Code) yield return "code";
        if (before.Name != after.Name) yield return "name";
        if (before.ContactName != after.ContactName) yield return "contactName";
        if (before.Phone != after.Phone) yield return "phone";
        if (before.Email != after.Email) yield return "email";
        if (before.Notes != after.Notes) yield return "notes";
    }

    private sealed record AuditSnapshot(string Code, string Name, bool Active, long Version, string[]? ChangedFields)
    {
        public static AuditSnapshot From(SupplierView supplier, string[]? changedFields = null) =>
            new(supplier.Code, supplier.Name, supplier.Active, supplier.Version, changedFields);
    }
}
