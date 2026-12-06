# ADR-017 — Supplier catalogue scope and receipt references

**Status** — IMS-012 engineering decision for synthetic development, subject to company validation in IMS-001.

**IMS-001 follow-up.** The company confirmed supplier fields without full address, restricted contacts and verified delivery evidence. A future Storekeeper selector needs a narrower grant. Supplier code uniqueness and delivery-reference duplicate policy are independent. See [Q-08](../requirements/company-validation.md#q-08--supplier-and-delivery-evidence).

The public `code` and database `reference` denote the same supplier identifier. Store display spelling after trimming and NFC normalization. Derive `reference_key` with invariant uppercase and enforce its uniqueness across active and archived rows with ordinal database collation. The supplier schema supports a contact name, phone, email and notes. The earlier HTTP proposal included an address without a corresponding requirement or persistence field. Address remains a company decision and the strict write contract rejects that property.

`suppliers.read` permits the supplier summary. Contact details and notes require both `suppliers.read` and `suppliers.update`, the existing grants used by staff who maintain those fields. Staff Viewer receives null for the restricted fields while RP-D04 is open. Full mutation responses require this same scope together with the operation grant. The shared transaction executor rechecks both before claiming or replaying an operation. Recovery uses the same gate and returns references only. Receipts retain the authorized original response for replay. Audit snapshots retain supplier code, name, lifecycle, revisions and which fields changed, with contact and notes values excluded. IMS-001 and IMS-036 own decisions about wider disclosure and retention.

The immutable stock posting header carries the optional supplier UUID and its delivery reference. A restrictive foreign key preserves historic links after archive. Receipt posting, supplier updates and archive share the supplier row lock. IMS-016 acquires that lock after the affected stock positions, materials, categories and units, then validates active state and delivery evidence. The receipt evidence rules are recorded in ADR-018. [Verified receipts](018-stock-receipt-evidence-and-visibility.md)

Traceability covers FR-SUP-01, UI-06, API-D02 and RP-D04. [Supplier API](../architecture/api-design.md#5-catalogue-suppliers-and-stock-reads) · [Database lock protocol](../architecture/database-design.md#9-transaction-protocol-concurrency-and-idempotency)
