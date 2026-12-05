# ADR-018 — Verified receipt evidence and stock read scope

**Status** — IMS-016 engineering decision for synthetic development. Company validation remains with IMS-001.

## Receipt evidence and consistency

`PostStockReceipt` records an authorized staff member’s confirmation of a physical delivery. Every new receipt requires a nonblank single-line delivery reference of up to 128 characters. A linked supplier must be active. When the supplier is absent, the existing `notes` field carries the exception reason on the posting header. Notes are optional for linked receipts. Staff must include a supplier when applicable under the approved procedure. Company validation still owns the permitted exceptions and the verification procedure.

The existing executor revalidates the actor and claims the actor-scoped key before the stock writer locks positions, materials, categories, units and the supplier in their established order. Each material requires active compatible metadata and an approved opening establishment, including an approved zero baseline. The writer checks cumulative quantities and commits the posting, movements, projections, audit and operation result together. Repeated materials retain separate ordered movement lines and share one physical and projection revision increment per affected material. Reserved quantity stays unchanged.

The request must fit the material’s approved scale before fingerprint version 1 canonicalizes decimal values. The command rechecks scale against the locked material before writing. An omitted effective date stays null in the fingerprint and resolves to the current Colombo date for a new claim. The result contains the original balance snapshots and references on replay. The executor uses PostgreSQL’s microsecond precision for the recorded and committed UTC times. Business audit retains actor attribution, supplier UUID, delivery reference, movement references and the before/after position state. Receipt notes remain on the immutable header.

The receipt migration allows linked receipts without a reason and retains the previous evidence rules for opening and in-stock waste. A PostgreSQL `CHECK ... NOT VALID` enforces the delivery reference for new rows while preserving earlier synthetic history with missing references. The `PostStockReceipt` movement trigger requires the approved opening record in addition to the established-position check. The runtime account has no ledger edit or delete grants. A downgrade that conflicts with the earlier reason rule fails transactionally. [Database design](../architecture/database-design.md#5-table-definitions--inventory-and-job-management)

## Read scope and history

Factory Manager, Management Approver and Staff Viewer use standard stock and history reads when they hold the relevant effective grants. Receipt responses, replay and operation recovery require the posting grant and current standard balance and movement scope. Linking a supplier requires `suppliers.read`. History can include the supplier UUID and receipt evidence with that grant. Without it, receipt evidence is redacted and the corresponding query filters are denied. Supplier contacts and account security fields are excluded from history.

An independent `GET /api/v1/stock/lookup?code=…` preserves the existing material lookup contract. It returns active code, name, unit symbol and available quantity only. Pending opening produces null and an approved zero produces a decimal string. The full balance list and posting detail use a consistent PostgreSQL snapshot per response. Standard balances classify pending as `uninitialized`, initialized with null threshold as `unconfigured`, and initialized active stock at or below its threshold as `low`. Initialized archived items with a configured threshold are `normal` and retain `active: false`.

History preserves immutable quantities and references when a material or supplier is archived. Material and actor labels reflect the current authorized records. Unit identity comes from the original movement and its protected unit reference. A current supplier label can be resolved through the authorized supplier catalogue. Jobs, future movements and the company validation of restricted visibility remain with their existing issue owners. [Stock API](../architecture/api-design.md#5-catalogue-suppliers-and-stock-reads)

Traceability covers FR-STK-01/03/04/08, FR-MAT-02/03, UC-01/06, API-T05/T08, BR-T01/T13/T14/T17, DB-T04–06 and UI-03/07/10. [Requirements](../requirements/SRS.md) · [Backlog and company decisions](../planning/development-backlog.md)
