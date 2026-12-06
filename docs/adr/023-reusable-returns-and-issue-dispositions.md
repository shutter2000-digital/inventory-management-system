# ADR 023 — Reusable returns and issue dispositions

- Status — Accepted for routine IMS-022 returns
- Date — 2026-12-06
- Applies to [IMS-022](https://github.com/shutter2000-digital/inventory-management-system/issues/22), [Q-06](../requirements/company-validation.md#q-06--returns-waste-and-replacements) and the [stock API](../architecture/api-design.md#verified-reusable-returns)

## Verified material and source evidence

Staff verify the condition and suitability of the returned material and record a reason. Aggregate reusable length is sufficient. For guide rails, bottom bars and slats, 1.00 m of continuous material is company guidance for staff assessing fit. Material suitability and the exact quantity in its base unit determine the posting. No individual remnant or cut records are collected.

A return references an immutable, committed source-aware issue, including reserved job issues, unreserved job issues, and authorized non-job issues. The server gets the material ID, historical unit, precision, and any job requirement from that movement. Quantities are positive exact decimal strings. Source precision is checked on submission before hashing and checked again under lock. The current Colombo business date applies to a new return.

Original issues, including those on Completed and Cancelled jobs, retain their original quantity, source mode, and consumption events. A return increases on-hand and available stock. Outstanding reservations, approved BOM revisions, and job status stay as recorded. A new authorized allocation or issue is a separate operation.

## Immutable ledger and capacity

Each submitted line creates a positive `reusable_return` movement and exactly one `ims.issue_dispositions` row. Both carry the original source association through the disposition. The return movement uses the original stable requirement ID when present. The database compares both sides of the source link and checks material, unit, quantity, receipt, sequence, actor, and times. The receipt and audit belong to the same committed operation. The migration refuses downgrade while return history exists.

For an original issue of quantity E, T is the committed reusable-return total and W is the committed post-issue waste total. Capacity is C = E − T − W. In this release, W is zero. Repeated issue IDs are accepted as ordered lines. Each line consumes the capacity left by earlier lines in the same request. The total physical delta per material advances each revision once, regardless of the number of lines.

Effective net issued I is total issued minus reusable returns. PostgreSQL `ims.effective_net_issued` supplies the same ledger-derived calculation to job reads and issue and reservation reconciliation. The approved requirement and existing reservations define U = max(0, Q − I − S). Post-issue waste will remain part of I.

## Transaction and data visibility

The shared business executor locks the actor account and claims the actor’s operation receipt. The writer locks affected job roots in canonical UUID order, then affected positions and materials. Catalogue context locks categories and units in that order. The return then rereads the source set and sums dispositions under those parent locks. A changed set restarts the transaction. Immutable issue and disposition rows need only reads. Other job materials and reservation rows need no extra locks because the operation stages no changes to them.

The source position serializes every return against that material. Deferred checks require a matching movement and disposition, remaining capacity, and the new projection revision and aggregate stock effect. The runtime has SELECT and INSERT on dispositions. Owner triggers protect UPDATE, DELETE and TRUNCATE. A narrowly scoped definer trigger checks the audit pairing without granting runtime reads of business audit rows.

Existing archive rules allow an otherwise eligible zero-stock material to be archived even if historic issues have remaining disposition capacity. Its authorized history remains readable. Returns against archived or incompatible sources fail with `stock.returnSourceIneligible` and are referred to the Factory Manager. Valid returns require active material, category and compatible unit, with recorded opening evidence.

The action requires `stock.return.post`, standard material, balance and movement visibility, and `jobs.read` for job sources. A fresh call conceals a job source from a caller lacking job visibility. The same rule applies to disposition details. Movement and posting history retain physical stock evidence and redact job-linked return reason, issue and disposition references, and job fields. Same-key replay and status recovery revalidate the actor and job scope. Committed results preserve their original stock and capacity snapshots, including after midnight or a later posting.

## Follow-on workflows

- **IMS-023** reads approved quantities, effective net issued, outstanding reservations and unallocated demand under the job and material lock order. Reconcile material obligations against original issues, recorded returns and future explicit waste evidence. Ordinary completion uses authenticated Factory Manager confirmation after Supervisor installation and customer handover confirmation under Q04-D4. Completion and cancellation release unused allocations atomically under Q05-D6. Previously issued stock requires a separate disposition if applicable. Exceptional closure remains with IMS-028/030.
- **IMS-025** reads `GetIssueDispositions` from an authorized original movement. Display the original issued quantity, previous returns, historical unit and current capacity. Review the ordered lines and reasons with the user before `PostStockReturn`. Link the original and return movements from the committed result. Reuse `BusinessCommand` recovery and refetch the source, job and balance after confirmation. A competing disposition can exhaust capacity between preview and confirmation.
- **IMS-028** settles Q-06d approval triggers, thresholds, independence, and replacement/overrun authority. In-stock damage needs a Director-approved bound request and current H/R checks before a physical deduction. Post-issue waste uses the original source and the same capacity and parent locks. It creates no stock movement and remains part of net issued.
- **IMS-029** can add approved `return_compensation` and `waste_compensation` with real source and correction relationships and immutable compensating evidence. Before reducing an effective original issue, reconcile dependent returns and waste against the revised E. Before reversing a reusable return, verify sufficient available stock and recheck job commitments, with explicit approved reservation treatment. Reducing an effective waste disposition changes W alone. If the material is later reusable, a separate authorized return links back to the original issue and keeps the full evidence chain.
- **IMS-030** applies bounded approval and decision contracts to exceptional job changes. Bind replacement, overrun, or exceptional closure to the exact authorized job, material, quantity, revision and source evidence. Verify current commitments when the approved effect executes. The current schema has no correction columns or public waste, write-off, or compensation routes.
