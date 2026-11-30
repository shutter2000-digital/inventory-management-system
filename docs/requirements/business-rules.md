# IMS — Inventory Business Rules

**Version:** 0.1.0  
**Date:** 2026-11-30  
**Status:** Proposed engineering baseline; company validation pending  
**Canonical path:** `docs/requirements/business-rules.md`  
**Parent specification:** [SRS.md](SRS.md), sections 4–7, 10–12

## 1. Purpose and authority

This document elaborates SRS rules BR-01 through BR-15 without renumbering them. The SRS remains the requirements baseline; this document supplies detailed operational semantics. Update both in the same pull request if a rule changes. The initial interview supports manual material tracking, job-card workflows, physical stock counts, and the need for consolidated stock inflows, outflows and balances. Reservations, approval controls, lifecycle states and the detailed safeguards below are proposed designs, not established company procedures. Synthetic examples do not represent company data.

## 2. Inventory model and vocabulary

A material has a stable internal identity, code, name, category, base unit, permitted quantity precision, optional low-stock threshold and active status. The MVP assumes one logical usable-stock location (Q-02). Storage categories can distinguish raw materials and spares without implying independent warehouse balances. Do not mix quantities of different materials or measurement units. Finished goods tracking, serial numbers, batch tracking and quarantine stock are deferred unless the company identifies a need.

| Term | Definition |
|---|---|
| On-hand (H) | Usable physical stock represented by committed inventory movements. Excludes material already issued or removed as unusable. |
| Reserved (R) | Unconsumed active allocations to specific jobs. A reservation is a commitment, not a physical movement. |
| Available (A) | H − R; quantity that can be allocated or issued without consuming another job's reservation. |
| Net issued (I) | Original job issues less usable returns and applicable issue reversals. Includes issued material subsequently recorded as waste. |
| Unallocated requirement | max(0, required − net issued − remaining reservation). This is a planning indicator, not a delivery guarantee. |
| Unallocated shortage | Unallocated requirement in excess of currently available stock, evaluated per job/material at the time of viewing. Multiple jobs may compete for the same availability. |

The committed movement ledger is authoritative for H; active reservation records are authoritative for R. A transactional balance projection may be used for efficient reads, but cannot be independently edited. Reconcile projections against the underlying records.

## 3. Quantity rules (BR-01, BR-02, BR-03, BR-07, BR-12)

- Calculate H as opening + receipts + reusable returns + positive adjustments − issues − in-stock waste − negative adjustments, including signed approved compensating movements.
- Enforce H ≥ 0, R ≥ 0 and A ≥ 0 at transaction commit. A physical count observation may be lower than R; record the discrepancy without changing the ledger until the allocation conflict is resolved.
- All movement and reservation input quantities must be positive; direction is determined by event type. Counted quantities may be zero. A zero-difference count needs no stock adjustment.
- Use exact decimal arithmetic and validate each quantity against its material unit and precision. Do not silently round or convert units. Candidate units are piece (integer), metre (decimal) and litre (decimal); actual unit definitions and precision await Q-01. No fixed precision is assumed here.
- Do not change the base unit or its meaning after transactions exist without a controlled migration or new material identity. Material names may be corrected without reinterpreting history.
- Archive only when usable balance and active reservations are zero and no unresolved stock transaction remains. Preserve historical references. Never reuse material identity for a different physical item.

## 4. Event catalogue (BR-01–06, BR-08–10)

For a positive quantity q, the following effects apply to a single material. Effects must be committed atomically with source records and audit metadata.

| Operation | ΔH | ΔR | ΔA | Preconditions / reference |
|---|---:|---:|---:|---|
| Opening | +q | 0 | +q | Verified opening baseline; migration approval; unique opening identity |
| Receipt | +q | 0 | +q | Active material; verified delivery; supplier where applicable |
| Reserve | 0 | +q | −q | Active job; q ≤ A and remaining unallocated requirement |
| Release | 0 | −q | +q | Existing active reservation; q ≤ its unconsumed quantity |
| Reserved issue | −q | −q | 0 | Active job; q ≤ its own remaining reservation |
| Unreserved issue | −q | 0 | −q | q ≤ A; active job or authorized non-job purpose |
| Reusable return | +q | 0 | +q | Original issue; return/disposition limit; accepted reusable condition |
| In-stock waste | −q | 0 | −q | Verified unusable stock; reason; q ≤ A or resolve reservation conflict first |
| Post-issue waste | 0 | 0 | 0 | Original issue; record disposition only; no second deduction |
| Count observation | 0 | 0 | 0 | Observed quantity, expected H, actor, count time and stock version |
| Approved positive adjustment | +q | 0 | +q | Valid approved count/reconciliation evidence and reason |
| Approved negative adjustment | −q | 0 | −q | Valid approved evidence; final H ≥ R |
| Compensating correction | depends | depends | depends | Original record, reason, authorization, dependency checks, invariant validation |

Reservations/releases and post-issue dispositions are auditable events, not physical stock movements. A single request may contain multiple lines; either every line is committed or none is. No automatically generated purchase order, invoice or payment event.

## 5. Job lifecycle and allocation (BR-02–04, BR-14)

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Active: Authorized job card
    Draft --> Cancelled: Cancel draft
    Active --> Completed: Reconcile usage and release reservations
    Active --> Cancelled: Reconcile usage and release reservations
    Completed --> [*]
    Cancelled --> [*]
```

### 5.1 Job requirements

- Create one unique job card reference, optional description, planned date and status. A draft may be prepared without allocating stock. Activation records the authorized business step; payment/quotation approval remains outside the IMS.
- Each job/material requirement has an approved quantity in the base unit. Aggregate multiple entries for the same material when checking availability and requirement limits.
- Only active jobs may reserve or receive new issues. Do not lower the requirement below the committed quantity (net issued + active reservation); release excess reservation first or authorize a documented requirement exception. An unreserved issue above the outstanding unallocated requirement requires an approved requirement change or explicit exception.
- Partial reservation is a proposed MVP default: a user may choose an amount up to available and unallocated demand. Unfulfilled demand remains visible; no automatic reservation, automatic priority or automatic backorder is implied. Do not silently reduce a requested quantity if it cannot be fully reserved.
- When issuing a mixed reserved/unreserved quantity, post explicit lines atomically. Never spend another job's allocation. A usable return restores general availability, not a new reservation; re-reserve explicitly if the active job still needs it.
- Readiness is computed per material; show issued, reserved and unallocated amounts separately. A job is fully covered when every requirement has zero unallocated amount. Distinguish covered by reservation from actually issued.

### 5.2 Closing and cancellation

Completion requires review of material usage, remaining requirements and unresolved exceptions; cancellation requires a reason. Both transitions release outstanding reservations in the same transaction and retain all posted history. Cancelled jobs do not automatically return previously issued stock; staff record verified returns, waste or retained usage separately. Authorized corrections and returns to closed jobs are permitted without reopening the job, with explicit audit evidence. Reopening is deferred unless approved.

## 6. Returns, waste and corrections (BR-05, BR-06, BR-08)

- Returns and post-issue waste reference an original issue line (including material/job). Cumulative reusable returns + post-issue waste must not exceed the effective original issued quantity. Reject a return from the wrong material or a quantity already disposed of.
- Post-issue waste remains part of net issued quantity because it has left usable stock. Reports distinguish net issue, post-issue waste and net issue excluding recorded waste. A wasted material may require an authorized requirement increase to obtain a replacement; do not silently mark a job as ready when usable material is lost. The operational definition of readiness/consumption after waste requires Q-06 confirmation; until then show waste explicitly as an exception requiring staff review.
- In-stock waste reduces usable stock once. Record reason and source context. If reserved material is affected, first resolve the allocation conflict with an authorized release or reallocation. No automatic disposal or quarantine process is implied.
- A usable remnant may be returned only in the approved unit and precision and against the appropriate issue. Do not count cut pieces as interchangeable with full-length material unless the company agrees to that representation (Q-01/Q-06).
- Posted records are immutable. Correction transactions must identify the original record, actor, reason and approval where required. A correction that would invalidate dependent reservations, issues, returns or waste must be rejected until those dependencies have been reconciled. Reversing a reserved issue requires explicit handling of its original reservation; never recreate an allocation automatically for a completed/cancelled job. Exact allowed reversal combinations are to be refined in the domain design.

## 7. Opening balances and reconciliation (BR-09, BR-10)

1. Establish an approved material catalogue, count date and source data; validate units, duplicate codes, invalid quantities and unresolved differences before migration.
2. Record one attributable opening event per material for the approved migration (zero may be explicitly documented without a positive movement). Repeated import must not create duplicate openings. Do not invent historical transactions. Do not allow normal posting for a material before its opening baseline has been established.
3. Capture physical count, expected on-hand, timestamp, actor and a committed stock version. Count observation alone never changes H.
4. For a nonzero discrepancy, create an adjustment request with count/reference and reason. Suggested state model: Pending → Posted or Rejected. A stale request must be refreshed or reconciled and re-authorized; it cannot be blindly approved.
5. Approver verifies the current stock version and reservation conflicts. The requester cannot approve their own request under the provisional SRS separation-of-duties policy (Q-03). Resolve H < R before posting a negative adjustment; retain evidence of the physical count.
6. Approval and ledger adjustment post atomically. Rejecting a request does not affect balances. Any later correction is a separate attributable operation.

## 8. Time, thresholds and reporting (BR-11, BR-13)

Record effective date separately from actual server-recorded timestamp. Store audit timestamps consistently (UTC recommended) and display Asia/Colombo time. Current-date posting is the proposed MVP default; disable backdating pending Q-12. For as-of reporting, define the cut-off and time zone explicitly; historical available stock requires reconstructable reservation history. Do not represent current reservations as historical reservations.

Flag low stock when A ≤ the configured threshold, including zero. Distinguish unconfigured thresholds from zero thresholds. Alerts are advisory and should lead to a factory-manager review of job requirements and supplier availability. No automatic purchase or customer scheduling commitment. Display quantity and unit together; do not sum pieces and litres into one total.

## 9. Transaction integrity and authorization (BR-15)

- Enforce permissions on the server for all actions; use the provisional SRS role matrix until the separate roles document is validated. Do not trust UI state or caller-provided identity.
- A posting request carries a unique operation identifier. Replaying the same operation with the same payload returns its prior outcome without another posting; reject reuse with a different payload. Use a durable uniqueness constraint.
- Validate current material/job status, requirement limits, stock constraints, reservation and disposition references within a database transaction. Serialize conflicting operations or use version checks with safe retries. Lock affected records in consistent order when multiple materials are involved.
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
| BR-T09 | 8/2/6; dispose of 1 in-stock damaged unit | 7/2/5; one physical movement | AT-04 |
| BR-T10 | 8/5/3; physical count 4 | Count retained; H unchanged; adjustment blocked until allocation conflict resolved | AT-05 |
| BR-T11 | Count recorded at H=10; receipt 2 posts before adjustment approval | Stale evidence rejected or sent for reconciliation | AT-05 |
| BR-T12 | Two parallel unreserved issues of 6 from 10 available | At most one succeeds; H=4 if one succeeds; no overspend | AT-03 |
| BR-T13 | Retry a successfully posted receipt with identical operation ID | Same outcome; no second movement | AT-03 |
| BR-T14 | Fractional quantity for a piece-only material; zero or negative movement input | Reject; no stock change | AT-02 |
| BR-T15 | Active job has 3 remaining reservations; close with usage reconciled | Reservation released atomically; job history preserved | AT-07 |
| BR-T16 | Viewer attempts direct stock posting; requester attempts self-approval | Both rejected; no stock change | AT-06 |
| BR-T17 | H=4; R=2; configured threshold=2 | A=2, low-stock flag; no automatic purchase | AT-08 |
| BR-T18 | Original issue 3 already has 1 return; attempt full reversal without resolving dependency | Reject; preserve history and invariants | AT-04, AT-01 |

## 11. Decisions requiring validation

These are engineering proposals for development with synthetic data, not a record of company approval.

| ID | Proposed default | Required validation / alternative | SRS question |
|---|---|---|---|
| D-01 | Single usable-stock location | Confirm separate stores, bins, finished goods, damage or remnant tracking | Q-02 |
| D-02 | Per-material base unit and precision; no automatic conversions | Obtain sample material list and actual measurement practices | Q-01 |
| D-03 | Draft/Active/Completed/Cancelled jobs | Confirm job reference, activation, closure and authorization | Q-04 |
| D-04 | Explicit partial reservations; no automatic allocation | Confirm reservation workflow, priority, shortages and cancellation handling | Q-05 |
| D-05 | Returns linked to issues; waste disposition separated; waste requires readiness review | Confirm reusable remnants, replacement needs and job material accounting | Q-06 |
| D-06 | Distinct adjustment requester and approver | Confirm eligible staff and any controlled alternative for a small team | Q-03 |
| D-07 | Approved opening ledger and no backdating | Confirm migration baseline, import sample and historic reporting | Q-07, Q-12 |
| D-08 | No cost valuation, automated purchasing, serial/batch tracking in MVP | Confirm whether any is essential to company acceptance | Q-08, Q-12 |

Resolve D-01 through D-05 before locking the physical schema. Prototype with proposed defaults if feedback is pending; record changes through ADRs/requirements updates. D-06/D-07 must be approved before live operation.

## 12. Revision and traceability

Keep BR IDs stable and reference them in domain code, tests and pull requests. BR-T cases elaborate the SRS acceptance scenarios; they do not replace the full test plan. Next documents: `roles-and-permissions.md`, `use-cases.md`, `../architecture/domain-model.md` and `../architecture/database-design.md`. This draft does not constitute a finalized schema or API contract.
