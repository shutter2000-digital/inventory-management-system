# ADR-019 — Draft job snapshots and transaction locks

**Status** — IMS-019 foundation. The Q-05 activation interaction and approval authority are under review.

## Job and requirement identity

Use the existing external job reference and a short title. Keep a stable internal UUID. Trim and NFC-normalize the display reference, then use the catalogue's invariant uppercase key with PostgreSQL `C` collation and a unique index across all states. Concurrent equivalents conflict with `job.duplicateReference`. Reference and title stay fixed in the draft API. Commercial prerequisites remain with authorized staff outside IMS.

A job/material pair has one stable requirement UUID. Store the material's base-unit identity and precision on that row. A job starts with version 0 and requirement revision 1. The initial snapshot can be empty. Each draft mutation advances the job version and appends an immutable complete snapshot. Each line stores its quantity and the snapshot number at which that line last changed. Copy an unchanged line with the same version. For a new line, the caller must explicitly submit a null expected requirement version. Removal is outside this draft contract.

Separate relational revision headers and lines keep previous quantities and unit identity queryable. A bounded snapshot copy keeps drafts simple and provides exact old estimates for reporting. A single mutable document would lose stable relational links. A per-line-only event stream would make coherent reviewed BOM revisions harder to identify and validate.

## Database and approval boundaries

- `ims.jobs` holds the current requirement revision and nullable original and current approved revision numbers. Deferred composite FKs bind each pointer to a revision of the same job. The first approved pointer cannot change once established and approved pointers require signed snapshot evidence.
- `ims.job_requirements` holds stable unique job/material identity and immutable base-unit and precision evidence. Restrictive material and unit FKs protect history. Catalogue unit meanings and material base unit or precision cannot change after requirement use. An archive permitted by stock and approval rules can leave an inactive material visible in a draft. Active approved demand blocks archive.
- `ims.job_requirement_revisions` links each snapshot to its creator, time, reason, expected line count and durable operation receipt. `ims.job_requirement_revision_lines` links the immutable quantities and line versions to the snapshot and same-job requirement identity. The database checks quantity range and submitted scale. An unchanged line must link back to its earlier version and quantity.
- Lines are accepted while their revision's receipt is pending. Deferred checks require the full set, current pointer and successful matching receipt. Runtime can insert draft evidence and advance the draft pointer and revision metadata. It cannot change lifecycle, supply approval evidence, edit history or modify reserved quantities.
- The EF migration uses the existing runtime/migrator split. The draft has no approval pointer or evidence. A future sign-off can append an approved copy of the exact reviewed snapshot and retain the reviewed draft reference in the approval audit. Later approved revisions can advance the current approved pointer. Keep the original pointer fixed and authorize replacements or overruns separately.

## Locks, replay and eligibility

The shared business operation first locks and revalidates the account, then claims the actor-scoped key. `IStockWriter.LockAsync` takes existing job roots in database UUID order before stock positions and materials in UUID order. Validating a selected material also locks its category and unit in the established order. Create locks the submitted material set with a new job UUID. PostgreSQL reference uniqueness coordinates concurrent creation.

A draft edit discovers all current materials plus its target. It locks the job and that plan, then rediscovers the set under lock. A changed set rolls back the attempt and uses the shared bounded recompute path. The job lock serializes draft and future commitment changes before lower-order dependent rows. Edits require the current job and line revisions and hold until audit and the original result commit. Pre-validate submitted decimal scale before fingerprint canonicalization and recheck the material under lock before storing.

Active materials with pending opening can describe draft demand. Report their opening state and check established opening again in any future command that commits stock. Archived materials cannot be added or revised. Existing snapshot references retain exact quantities and frozen units, together with the current material label and status. Same-key replay returns the original authorized result. Current reads return current state, and the existing recovery endpoint exposes only the job and changed requirement IDs after live action and read checks.

## IMS-020 handoff

1. Add reservations with restrictive links to the stable job/material requirement identity. Persist immutable allocation, release and consumption events linked to the operation and source when applicable. Derive remaining R from those events and A from H − R.
2. Discover all affected jobs and positions for an allocation or reallocation plan. Reuse the shared worker with jobs first, then positions, materials, catalogue and dependent source/evidence rows. Re-read and repeat a changed plan via the existing whole-transaction retry. Verify current permissions, requirement version, active materials, opening and both approved demand and available stock.
3. Use current approved requirements and commitments under lock. A normal revision cannot reduce approved quantity below effective net issue plus remaining reservations. Use only reviewed bound exception authority for excess, replacement, reduction or closure. Routine IMS-019 writes remain Draft-only.
4. With the reviewed Q-05 interaction, bind the reviewed BOM and atomically commit sign-off, activation, partial allocations, shortage basis, reservation events, projection revision, business audit and durable response. Expose explicit release and multi-job reallocation only with reviewed permission and scope. If the company chooses a separate immediate step, model a durable awaiting-allocation state and guarded finalization before allowing job issues.
5. Review new database grants in the reservation migration. Remove the relevant posting guard only for the complete reviewed source-aware path. Use exact-commit tests for insufficient availability, stale allocation, cross-job contention, rollback and scope loss. IMS-024 can then build the future UI from the implemented contract.

Storekeeper and Supervisor scope, exact sign-off and handover evidence, allocation interaction, exceptional waste/overrun approval and actual company UAT remain in the [IMS-001 decision register](../requirements/company-validation.md).
