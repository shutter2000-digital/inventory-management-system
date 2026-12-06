# ADR 024 — Job readiness and normal closure

- Status — Accepted for the IMS-023 backend
- Date — 2026-12-06
- Applies to [IMS-023](https://github.com/shutter2000-digital/inventory-management-system/issues/23), Q04-D4 and Q05-D6

## Company evidence and supported transitions

The Factory Manager digitally authorizes ordinary completion after installation and customer handover, based on confirmation from the responsible supervisor. The authenticated actor attests installation, handover and material reconciliation. The actor records the actual supervisor confirmation in bounded text or an existing evidence reference. An external handover reference is optional. Q04-D4 accepts this digital evidence. The two existing engineering bundles with `jobs.close` are Management Approver and Factory Manager. Company provisioning still follows Q-03 review.

Ordinary completion moves Active to Completed. IMS-023 supports the conservative case where effective net issued equals current approved quantity for each requirement, no reservation remains outstanding, and staff confirm reconciliation of physical usage. Issue disposition capacity measures how much could be disposed against an issue. Installed material may legitimately retain capacity. The company rule for ordinary under-consumption awaits review under IMS-028/030.

Ordinary cancellation moves Draft or Active to Cancelled. Cancellation requires a reason. Draft retains its unapproved revision history. Active cancellation accepts a job with zero effective net issued on each requirement, including issued stock already fully returned by verified transactions. Outstanding issued quantities require an explicit reviewed treatment. The application preserves the terminal outcome and the first and current approved BOM pointers on either transition.

## Readiness and review

`GetJobReadiness` uses one PostgreSQL repeatable-read snapshot for job, approval, material commitments, stock availability and stored closure evidence. It distinguishes original and current approved quantities. For each material, G is gross issued, T is reusable returned, I = G − T, S is outstanding reserved, and Q is currently approved. `ims.job_material_commitments` uses `ims.effective_net_issued`, the same ledger-derived value used in reservation and issue checks.

- Unallocated demand is U = max(0, Q − I − S). Remaining issue demand is D = max(0, Q − I).
- Coverage is `covered` when U is zero, `partiallyCovered` when some approved demand is covered, and `unallocated` when none is covered. A separate `fullyNetIssued` indicator follows D. Each calculation stays in one material’s exact historical unit.
- Standard stock visibility adds current free stock and, on active approved requirements, min(U, available). Several jobs may see the same free stock. The current stock figures and versions are redacted when standard stock scope is absent. Lifetime gross and returned totals use exact decimal strings that can exceed one stock position’s quantity range.
- Draft readiness has an empty approved requirement list and can supply a cancellation token. On a terminal job, current consumption arithmetic is historical and `materialObligationsActionable` is false. An authorized later return changes current net issued and stock while preserving the terminal decision and its reviewed snapshot.
- Readiness exposes the unavailable post-issue waste and replacement capabilities explicitly. The staff attestation addresses actual material suitability and reconciliation. Post-issue waste will remain in net issued when a reviewed disposition is enabled.

The opaque review token hashes job/version and approval pointers with ordered requirement identity, quantities, issued and returned totals, and reservation changes. The sum of 1 + version over owned reservation rows detects allocation or release history even if outstanding quantity returns to the same value. General receipts and unrelated job stock changes do not invalidate a job’s review. A changed job version, approved revision, or token requires a fresh read and confirmation.

## Commands and persistence

`CompleteJob` and `CancelJob` require `jobs.close` and `jobs.read`, named staff authentication, CSRF and an actor-scoped operation key. Q05-D6 makes automatic release part of the closure authority. A separate `jobs.release` grant is required for discretionary releases through the existing release route. Closure results contain only job-scoped evidence and release references, so replay requires current job and closure scope. The original committed result remains recoverable after restart, midnight and later history changes.

The shared executor locks the actor and claims the receipt. The stock writer locks the job root, canonical positions and materials. The command checks the discovered set again, then uses category/unit context, immutable requirements, owned reservations and source-derived commitment facts. A changed affected set retries through the shared bounded policy. The job root serializes closure with activation, draft edits, issues, allocation/reallocation and returns. The read-only endpoint uses an MVCC snapshot.

`ims.job_closures` stores one immutable decision per job with the receipt, actor, previous and resulting versions, approved revision, Colombo date, UTC recording time, reason, applicable confirmation and the reviewed material state. The insert checks the still-open job, pending receipt and actual ledger-derived quantities. Deferred checks bind the terminal transition, audit and committed receipt to the evidence, reconcile reviewed releases, and require zero outstanding reservations. Runtime receives SELECT and INSERT on evidence. The migration preserves the earlier activation and reservation checks, restricts terminal transitions to the reviewed paths, and protects populated closure history from downgrade.

The existing reservation writer releases each outstanding allocation at full remaining quantity, with one immutable event and revision advance per reservation. Each affected material’s projection advances once. On-hand and physical revision are preserved, reserved decreases, and available increases. A closure with no outstanding reservation has no stock effect. Released reservation rows, original issue and return history, and prior approval evidence remain attributable.

## Follow-on work

- **IMS-024** uses `ListJobs` with its lifecycle filter and the existing draft revision and allocation preview queries. Use `GetJobReservations` and its event read for remaining allocations, release history and reallocation. Display approved per-material readiness, the original and current BOM, U and D, and free stock as a separate indicator. Use current capabilities and state for action visibility, and scoped `protectedQueryKey` values for readiness, reservations and job history.
- **IMS-025** reviews source-aware issue allocations and live capacities through `GetIssueDispositions`. Read readiness and outstanding reservations before showing the closure confirmation. Use the separate completion and cancellation DTOs. Capture the attestations, supervisor evidence and optional external reference for completion, or a meaningful cancellation reason. Show the blockers and forecast release of unused commitments alongside the independent return workflow. Refresh and ask for review on `job.staleClosureReview`. Reuse the existing `BusinessCommand` key and recovery path, then show the committed result and fresh authorized historical state separately.
- **IMS-026** runs the synthetic sequence below and verifies multi-material releases, terminal restrictions, and historical returns. Retain exact-head API, browser and SQL evidence. Post-issue waste, write-off and exceptions remain blocked scenarios until their policy and implementation are verified.
- **IMS-028/030** own the bound one-decision workflow for unreconciled usage, exceptions to normal completion or cancellation, replacement and overrun. Retain the confirmed handover authority, canonical locks, original approvals and attributable decisions.

### IMS-026 synthetic verification sequence

1. Create an exact two-decimal material through the catalogue. Submit an opening quantity of 2.00 and approve it using a distinct authorized staff actor. Receive 2.00 through the verified receipt route. Expect H=4, R=0, A=4.
2. Prepare job A with a draft requirement of 10.00. Read the draft allocation preview and activate it with the Factory Manager’s digital sign-off. Inspect the initial reservation of 4.00 and unallocated demand of 6.00. Receive another 8.00 into general availability.
3. Post a reserved issue of 3.00 and an unreserved job issue of 4.00. Return 1.00 from the unreserved issue using the original movement. Read readiness and the disposition page. Expect Q=10, G=7, T=1, I=6, S=1, U=3, D=4, H=6, R=1 and A=5.
4. Issue the last 1.00 reservation and another unreserved 3.00. Fetch a fresh review token and complete job A after synthetic installation, handover and supervisor confirmation. Verify I=10 in the committed closure snapshot and H=2, R=0, A=2 through the stock balance read.
5. Prepare and activate job B for 3.00. Verify its partial reservation of 2.00. Cancel from a fresh readiness review with a reason. Verify one release of 2.00, terminal status, H=2, R=0, A=2 and a single projection revision advance.
6. Attempt job issues against each terminal job and verify rejection. Post a verified historical return of 1.00 from job A’s original reserved issue. Expect H=3, R=0, A=3 and live I=9. Compare the original closure outcome and its I=10 snapshot with the current historical view.
7. Reconcile immutable physical movements, both reservation histories, issue dispositions, approval snapshots, closure records, audit and operation receipts. Verify same-key recovery on a committed closure and record any blocked mandatory waste or write-off scenario separately.
