# IMS — Inventory Business Rules

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Company-informed business rules with open policies in the decision register\
**Canonical path:** `docs/requirements/business-rules.md`  
**Parent specification:** [SRS.md](SRS.md), sections 4–7, 10–12

## 1. Purpose and authority

This document elaborates SRS BR-01 through BR-15. Update both when a rule changes. The [IMS-001 register](company-validation.md) records company decisions and open policies. Examples use independently fabricated data.

## 2. Inventory model and vocabulary

A material has a stable internal identity, unique code, name, category, base unit, precision, optional low-stock threshold and active status. One logical usable-stock position per material covers the factory (Q-02). Categories do not create warehouse or bin balances. Record material leaving for a job as an issue. Transfers, installation-site stock, finished goods, sellable scrap, quarantine, serial and batch/lot stock are outside scope.

| Term | Definition |
|---|---|
| On-hand (H) | Usable physical stock represented by committed inventory movements. Excludes material already issued or removed as unusable. |
| Reserved (R) | Unconsumed active allocations to specific jobs. A reservation is a commitment, not a physical movement. |
| Available (A) | H − R; quantity that can be allocated or issued without consuming another job's reservation. |
| Net issued (I) | Original job issues less usable returns and applicable issue reversals. Includes issued material subsequently recorded as waste. |
| Unallocated requirement | max(0, required − net issued − remaining reservation). This is a planning indicator, not a delivery guarantee. |
| Unallocated shortage | Unallocated requirement remaining after the initial allocation. Show free stock separately since other jobs may compete for it. |

The committed movement ledger is authoritative for H; active reservation records are authoritative for R. A transactional balance projection may be used for efficient reads, but cannot be independently edited. Reconcile projections against the underlying records.

## 3. Quantity rules (BR-01, BR-02, BR-03, BR-07, BR-12)

- Calculate H as opening + receipts + reusable returns + positive adjustments − issues − in-stock waste − negative adjustments, including signed approved compensating movements.
- Enforce H ≥ 0, R ≥ 0 and A ≥ 0 at transaction commit. A physical count observation may be lower than R; record the discrepancy without changing the ledger until the allocation conflict is resolved.
- All movement and reservation input quantities must be positive; direction is determined by event type. Counted quantities may be zero. A zero-difference count needs no stock adjustment.
- Use exact decimals with each material's configured base unit and approved precision. Q-01 supports pieces, metres, kilograms, litres, boxes and packets as appropriate. Use normally whole counts and at most two decimals in continuous company operation. Staff convert purchases before posting. Preserve generic engineering support through six places and retain valid historical quantities.
- Do not change the base unit or its meaning after transactions exist without a controlled migration or new material identity. Material names may be corrected without reinterpreting history.
- Archive only when usable balance and active reservations are zero and no unresolved stock transaction remains. Preserve historical references. Never reuse material identity for a different physical item.

## 4. Event catalogue (BR-01–06, BR-08–10)

For a positive quantity q, the following effects apply to a single material. Effects must be committed atomically with source records and audit metadata.

| Operation | ΔH | ΔR | ΔA | Preconditions / reference |
|---|---:|---:|---:|---|
| Opening | +q | 0 | +q | Verified opening baseline; migration approval; unique opening identity |
| Receipt | +q | 0 | +q | Established opening, active material, verified usable quantity and delivery evidence, and active supplier or written emergency reason. Q-08 adds a reviewed duplicate guard. |
| Reserve | 0 | +q | −q | Active job or reviewed atomic activation, with q ≤ A and unallocated approved requirement |
| Release | 0 | −q | +q | Existing active reservation; q ≤ its unconsumed quantity |
| Reserved issue | −q | −q | 0 | Active job; q ≤ its own remaining reservation |
| Unreserved issue | −q | 0 | −q | q ≤ A; active job or authorized non-job purpose |
| Reusable return | +q | 0 | +q | Original issue; return/disposition limit; accepted reusable condition |
| In-stock write-off | −q | 0 | −q | Verified unusable stock, reason, Director approval and sufficient A after authorized allocation conflict resolution |
| Post-issue waste | 0 | 0 | 0 | Original job/issue, disposition limit and any required approvals under reviewed Q-06 policy |
| Count observation | 0 | 0 | 0 | Observed quantity, expected H, actor, count time and stock version |
| Approved positive adjustment | +q | 0 | +q | Valid approved count/reconciliation evidence and reason |
| Approved negative adjustment | −q | 0 | −q | Valid approved evidence; final H ≥ R |
| Compensating correction | depends | depends | depends | Original record, reason, authorization, dependency checks, invariant validation |

Reservations/releases and post-issue dispositions are auditable events, not physical stock movements. A single request may contain multiple lines; either every line is committed or none is. No automatically generated purchase order, invoice or payment event.

## 5. Job lifecycle and allocation (BR-02–04, BR-14)

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Active: Factory Manager sign-off and reviewed immediate allocation
    Draft --> Cancelled: Cancel draft
    Active --> Completed: Installation and handover, reconciliation and release
    Active --> Cancelled: Reconcile usage and release reservations
    Completed --> [*]
    Cancelled --> [*]
```

### 5.1 Job requirements

- A confirmed external job enters IMS with its unique external reference, short title/reference and internal identity. Measurement, quotation, acceptance and required advance remain external preconditions. Draft preparation has no stock effect.
- Record exact base-unit material requirements prepared by the Technical Estimator, Factory Manager or authorized delegated staff. Factory Manager authenticated digital sign-off fixes the first approved BOM (`Q04-D1`–`D3`); self-prepared BOM approval is permitted for ordinary operational activation (`Q04-D2`, distinct from independent opening/adjustment/write-off approvals), and an external signed reference is optional (`null` when omitted). Preserve approved revisions and attribution, with authorized replacements or overruns recorded separately.
- Routine reservations and issues require an active job. `ActivateJob` transitions Draft → Active, freezes the approved BOM revision and creates maximum eligible initial allocations atomically (`Q05-D1`–`D3`: `expectedAllocation = min(required, available)`, rejecting deliberate under-allocation while eligible stock remains available, and omitting reservations for verified zero allocations). Preserve net issued and reservations when reducing requirements, or require the exact approved exception. An excess issue needs separate bounded authority.
- Reserve immediately on activation (`Q05-D1`). Newly received stock enters general availability until explicitly allocated (`Q05-D4`), and activation never touches another job's existing reservations (`Q05-D5`). Factory Manager sets priority through activation order and explicit release or atomic reallocation.
- When issuing a mixed reserved/unreserved quantity, post explicit lines (`reserved`, `unreservedJob`) atomically in `POST /api/v1/stock/issues`; unreserved job demand is bounded by `max(0, approvedQuantity - effectiveNetIssued - outstandingReserved)`. Never spend another job's allocation. Authorized internal consumption uses `unreservedNonJob` with a meaningful descriptive purpose (requiring at least one letter or digit) and no fabricated job. A usable return restores general availability, not a new reservation; re-reserve explicitly if the active job still needs it.
- Show requirements, net issues, reservations, unallocated quantities and waste separately per material. Covered by reservation is a material status. Assess installation, handover and replacement needs separately.

### 5.2 Closing and cancellation

Completion follows installation and customer handover, authorized digitally by the Factory Manager after supervisor confirmation (`Q04-D4`). The authenticated actor attests material reconciliation. Cancellation requires a reason. Atomically release outstanding reservations on completion or cancellation (`Q05-D6`) and retain history for both. A later authorized return preserves the terminal state.

IMS-023 supports ordinary completion when effective net issued meets the approved BOM exactly. A Draft may be cancelled. Active cancellation requires zero effective net issued for each requirement, including verified fully returned material. Exceptional reconciliation and ordinary under-consumption await review under IMS-028/030. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

## 6. Returns, waste and corrections (BR-05, BR-06, BR-08)

- Returns and post-issue waste reference an original issue line (including material/job). Cumulative reusable returns + post-issue waste must not exceed the effective original issued quantity. Reject a return from the wrong material or a quantity already disposed of.
- Post-issue waste remains part of net issued. Preserve actual issues, usable returns, waste, original BOM, revisions and separate bounded replacement or overrun authority. Show waste explicitly for readiness review. Apply the reviewed Q-06d approval policy.
- In-stock damage reduces usable stock once through an exact request with verified inspection and handling evidence and an independent appointed Director decision. The deduction uses available stock. Resolve reservations separately and submit fresh evidence when either stock revision changes.
- Approved post-issue waste consumes disposition capacity and preserves the stock projection. It stays in net issued and creates its own settlement obligation. Ordinary completion and cancellation require that obligation to be reconciled through the authorized exceptional path.
- Record reusable returns in the original issue's base unit. A continuous remnant of at least 1.00 m is generally reusable for guide rails, bottom bars and slats when staff physically verify condition and fit. Track their usable length in aggregate. A sum cannot establish continuous piece length. Other materials retain their own suitability criteria. Apply the 1.00 m guidance when making the physical suitability decision. The reusable-return command records exact approved quantities in the original unit and uses the remaining issue capacity.
- Posted records are immutable. Correction transactions must identify the original record, actor, reason and approval where required. A correction that would invalidate dependent reservations, issues, returns or waste must be rejected until those dependencies have been reconciled. Reversing a reserved issue requires explicit handling of its original reservation; never recreate an allocation automatically for a completed/cancelled job. Exact allowed reversal combinations are to be refined in the domain design.

The IMS-028 proposal specifies source-specific correction limits, independent write-off and waste decisions, exact reservation treatment and bound job settlement. It keeps changes to usable stock, disposition capacity, and installation evidence as distinct effects. Enable each variant after its evidence, authority and tests are reviewed. [IMS-028 effects and combinations](../design/exception-correction-contracts.md)

## 7. Opening balances and reconciliation (BR-09, BR-10)

1. Verify the catalogue and complete a physical count. Factory Manager or authorized Storekeeper prepares category batches with signed count-sheet references. Split categories beyond 100 lines or 128 KiB per batch with attributable evidence for each.
2. A distinct Director approves each batch atomically. Each material establishes once. Verified zero has evidence, and pending opening blocks routine posting. Record observation date, actual effective business date and recorded time. Plan first-of-month cutover after readiness. Use mandatory manual opening and retain prior spreadsheets/books externally. Optional imports only prepare validated drafts.
3. Schedule quarterly full counts and monthly high-value spot checks. Capture physical count, expected on-hand, observation time, actor and physical ledger version. An observation alone does not change H.
4. For a nonzero discrepancy, create an adjustment request with count/reference and reason. Suggested state model: Pending → Posted or Rejected. A stale request must be refreshed or reconciled and re-authorized; it cannot be blindly approved.
5. A distinct authorized Director verifies current physical version and reservation constraints. Refuse self-approval even with combined roles. Resolve H < R through authorized allocation handling before posting a negative adjustment and retain physical evidence.
6. Approval and ledger adjustment post atomically. Rejecting a request does not affect balances. Any later correction is a separate attributable operation.

## 8. Time, thresholds and reporting (BR-11, BR-13)

Record effective business date separately from physical occurrence evidence, server-recorded UTC, approval and commit timestamps. New postings use the current Colombo business date until the Q-12 delayed-entry policy is reviewed and implemented. Validate opening, authorization and stock/reservation capacity at actual commit. Preserve committed dates and immutable history on replay and correction.

Effective-date views must state the timezone and recorded cutoff or approved snapshot policy. Historical availability requires H and R reconstructed at the same boundary. Set period-close policy before accepting late entries.

Flag low stock when A ≤ the configured threshold. Directors/Factory Manager maintain thresholds. Distinguish absent and zero thresholds from pending opening. Keep warnings in-app and advisory, and group report quantities by material and unit.

## 9. Transaction integrity and authorization (BR-15)

- Enforce current grants, independent actors and field scope on the server. The [roles specification](roles-and-permissions.md) records the company scope and current catalogue. Supervisor and Storekeeper variants need scoped API, recovery and UI review.
- Use an actor-scoped operation identifier. A same-key/same-payload replay returns its original result subject to current authorized scope. Changed payload conflicts. Supplier delivery evidence reuse is a separate Q-08 control for new submissions.
- Validate live state, requirement/disposition limits and stock/reservation capacity under locks. Lock jobs before positions and sort each set. Rediscover or retry when resource sets change. Roll back the whole operation if a guard fails.
- Commit movement, reservation/projection updates, disposition records and required audit evidence together. Never return success before commit. If a response is lost, retry with the same operation ID; do not create a new one.
- Audit significant transactions and master-data changes with actor, timestamp, entity, action, reason and appropriate before/after values. Do not expose credentials or confidential data. Historical actors remain identifiable after account deactivation.

## 10. Executable acceptance examples

All examples are synthetic and assume active materials/jobs and authorized actors unless stated otherwise. H/R/A are per material. Each case begins with its own initial state unless steps are explicitly sequential.

| ID | Given / action | Expected result | SRS trace |
|---|---|---|---|
| BR-T01 | H/R/A=0/0/0; approved opening or receipt 10 pieces | 10/0/10; one physical movement | AT-01 |
| BR-T02 | 10/0/10; reserve 3 for Job A | 10/3/7; no physical movement | AT-01 |
| BR-T03 | 10/3/7; issue 2 from Job A reservation | 8/1/7; 1 remains reserved | AT-01 |
| BR-T04 | 8/1/7; release remaining 1 | 8/0/8 | AT-01 |
| BR-T05 | 10/3/7; Job B requests unreserved issue 8 | Reject; balances unchanged | AT-02 |
| BR-T06 | 10/3/7; issue 3 reserved plus 2 unreserved to Job A with adequate requirement | 5/0/5; both lines commit together | AT-01 |
| BR-T07 | 7/0/7; original job issue 3, reusable return 1 | 8/0/8; net issued 2; no automatic reservation | AT-01 |
| BR-T08 | After T07, record 1 post-issue waste; then attempt return 2 | H unchanged; waste 1 recorded; excess return rejected | AT-04 |
| BR-T09 | H/R/A = 8/2/6 and independent Director approves a write-off of 1 under the reviewed policy | 7/2/5, one linked movement. Missing approval or allocation conflict blocks posting | AT-04 |
| BR-T10 | 8/5/3; physical count 4 | Count retained; H unchanged; adjustment blocked until allocation conflict resolved | AT-05 |
| BR-T11 | Count recorded at H=10; receipt 2 posts before adjustment approval | Stale evidence rejected or sent for reconciliation | AT-05 |
| BR-T12 | Two parallel unreserved issues of 6 from 10 available | At most one succeeds; H=4 if one succeeds; no overspend | AT-03 |
| BR-T13 | Retry a successfully posted receipt with identical operation ID | Same outcome; no second movement | AT-03 |
| BR-T14 | Fractional quantity for a piece-only material; zero or negative movement input | Reject; no stock change | AT-02 |
| BR-T15 | Active job has 3 remaining reservations and installation/handover or cancellation is recorded with usage reconciled | Reservations released atomically and prior issues preserved | AT-07 |
| BR-T16 | Viewer attempts direct stock posting; requester attempts self-approval | Both rejected; no stock change | AT-06 |
| BR-T17 | H=4; R=2; configured threshold=2 | A=2, low-stock flag; no automatic purchase | AT-08 |
| BR-T18 | Original issue 3 already has 1 return; attempt full reversal without resolving dependency | Reject; preserve history and invariants | AT-04, AT-01 |
| BR-T19 | Confirmed job has signed-off demand of 6 and A = 4 | Reviewed activation flow allocates 4 and shows shortage 2 with H unchanged. Failure rolls back activation | AT-01/03/07 |
| BR-T20 | New key repeats supplier delivery evidence, or authorized original key is replayed | New key follows Q-08 warning/block policy. Same-key lawful replay returns its original result | AT-03 |
| BR-T21 | Enter a delayed receipt or issue outside approved date scope | Reject with no stock effects. Future permitted cases preserve timestamps and enforce current capacity | AT-03/08 |

## 11. Operational decision links

| ID | Current disposition |
|---|---|
| D-01 | Confirmed single usable-stock location (Q-02). |
| D-02 | Confirmed configured units, manual conversion and company operating precision (Q-01). |
| D-03 | Minimal job reference, approved BOM, self-prepared FM approval, digital sign-off (optional external ref) and FM completion authority confirmed (`Q04-D1`–`D4`). |
| D-04 | Atomic activation with automatic maximum initial allocation (`min(required, available)`), partial/zero support, explicit later allocation, reservation protection and closure auto-release confirmed (`Q05-D1`–`D6`). |
| D-05 | Verified returns, fit-checked aggregate remnants and source-linked waste confirmed. Approval and replacement details under review (Q-06). |
| D-06 | Distinct Director approval for opening and count adjustment confirmed. Exceptional authority under review (Q-03/06). |
| D-07 | Verified manual opening confirmed. Late effective-date policy is separate (Q-07/12). |
| D-08 | Costs, purchasing and serial/batch scope excluded (Q-08/12). |

Use the [decision register](company-validation.md) for owners, release impact and follow-up.

## 12. Revision and traceability

Keep BR and BR-T IDs stable in domain code, tests and PRs. These expected scenarios inform [roles](roles-and-permissions.md), [use cases](use-cases.md), the [domain model](../architecture/domain-model.md) and the [database design](../architecture/database-design.md).
