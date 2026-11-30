# IMS — Use Cases and Operational Workflows

**Version:** 0.1.0  
**Date:** 2026-11-30  
**Status:** Proposed MVP workflow baseline; company validation pending  
**Canonical path:** `docs/requirements/use-cases.md`  
**Related documents:** [SRS](SRS.md), [Inventory business rules](business-rules.md), [Roles and permissions](roles-and-permissions.md)

## 1. Purpose and conventions

This specification elaborates the seven use cases in SRS section 7 without renumbering them, and adds supporting use cases UC-08–UC-14 to cover the remaining MVP requirements. It defines observable actor interactions, expected outcomes and exception handling, not screen layouts, API endpoints or database tables. It is intended to guide design, development and user acceptance testing (UAT). The SRS controls scope; the business rules control inventory invariants; the roles document controls permission grants. A workflow cannot bypass any of those controls.

The initial company interview established manual stock records, physical checking, job cards, manual usage records and the need for consolidated stock inflows, outflows and balances. Reservations, job states, independent approvals and other detailed controls below are proposed designs requiring confirmation, not descriptions of current company procedures. Use synthetic data until authorized to use real records.

**Actors:** MA = Management Approver; FM = Factory Manager; SV = Staff Viewer; OV = Operational Viewer; SA = System Administrator. The roles refer to the predefined system roles in `roles-and-permissions.md`, not a confirmed company reporting hierarchy. Multiple roles are possible, but no combination can bypass independent approval or domain constraints. Customers and suppliers are external business stakeholders, not application users in this MVP.

**Notation:** H = usable on-hand stock; R = remaining active reservations; A = H − R. Quantities are in the material's approved base unit. All numerical examples are synthetic.

## 2. Use-case catalogue

| ID | Use case | Primary actor(s) | MVP priority | Requirement trace |
|---|---|---|---|---|
| UC-01 | Receive stock | FM / MA | Must | FR-STK-01/03/08, FR-SUP-01 |
| UC-02 | Allocate material | FM / MA | Must | FR-JOB-02/03/05 |
| UC-03 | Issue material | FM / MA | Must | FR-STK-02/08, FR-JOB-04 |
| UC-04 | Return or record waste | FM / MA | Must | FR-STK-05/06/08 |
| UC-05 | Reconcile physical stock | FM / MA; distinct MA approver | Must | FR-REC-01–04 |
| UC-06 | Review stock status | MA / FM / SV; limited OV | Must | FR-STK-03/04, FR-RPT-01/02 |
| UC-07 | Manage accounts | SA | Must | FR-AUTH-03/04, FR-AUD-01/02 |
| UC-08 | Authenticate and end session | Named staff | Must | FR-AUTH-01/02 |
| UC-09 | Maintain catalogue and suppliers | FM / MA | Must | FR-MAT-01–04, FR-SUP-01, FR-ADM-01 |
| UC-10 | Create, activate and maintain job | FM / MA | Must | FR-JOB-01/02/05 |
| UC-11 | Complete or cancel job | FM / MA | Must | FR-JOB-06 |
| UC-12 | Prepare and approve opening stock | FM / MA; distinct MA approver | Must; bulk import should | FR-IMP-01/02 |
| UC-13 | Correct posted transactions | FM / MA; distinct MA approver | Must | FR-STK-07/08, FR-AUD-01 |
| UC-14 | Review reports and audit evidence | Scoped authorized users | Must; export/trends should | FR-RPT-02–04, FR-AUD-01/02 |

All use cases inherit FR-AUTH-02, BR-15 and relevant audit requirements. Optional features are not release blockers unless approved as scope changes.

## 3. Shared interaction and failure contract

For every protected action, authenticate an active account, check the action-specific permission and resource scope, validate input and current state, and enforce the applicable domain rules server-side. A browser-provided role or actor identifier is never authoritative. Display unit and quantity together, identify the target entity and show validation failures in actionable language. For multi-line postings, validate and commit the entire request atomically. Store movement, reservation/disposition updates and required audit evidence together. No success is displayed until the commit succeeds.

| Condition | Required system behavior |
|---|---|
| Missing, expired or invalid session | Deny protected action; request authentication without exposing business data. |
| Permission revoked / account disabled | Deny subsequent protected actions even if the old page remains open. |
| Invalid precision, quantity or reference | Identify the invalid field/line; preserve valid unsaved input where practical; no partial posting. |
| Insufficient availability / stale state | Return current permitted state and explain conflict; user reviews and resubmits a revised operation. Never silently reduce a requested quantity. |
| Duplicate identical posting operation ID | Return previous committed outcome; do not create another movement. |
| Same operation ID with changed payload | Reject conflicting reuse. A revised operation requires a new identifier. |
| Unknown outcome after network interruption | Recover/retry the same operation ID and unchanged payload before permitting a new posting. |
| Concurrent conflicting updates | Serialize or detect and safely retry; revalidate within transaction; preserve H ≥ R ≥ 0. |
| Internal failure | Roll back business mutation; show safe error; log sanitized diagnostic context. |

The UI may hide inaccessible actions and explain disabled actions, but direct API attempts must be subject to the same rules. The roles specification defines HTTP response conventions; concrete contracts belong to API design. Failed business postings must not produce a successful transaction record; security/audit diagnostics may still be retained.

## 4. Core use cases (SRS UC-01–UC-07)

### UC-01 — Receive stock

- **Actor / permission:** FM or MA (`stock.receipt.post`); catalogue/supplier lookup as authorized.
- **Trigger:** A delivery has been physically received and verified.
- **Preconditions:** Active material and approved unit; supplier and delivery reference where applicable; authorized actor.
- **Inputs:** Material(s), positive quantities, supplier, delivery reference, effective date and relevant notes. System derives actual actor and recorded timestamp.
- **Main flow:** (1) Find or select material and supplier. (2) Enter received quantity in base unit and delivery reference. (3) Review all lines against delivery. (4) Submit using a durable operation ID. (5) Server verifies unit, reference, current material state and duplicates. (6) Commit receipt movement(s) and audit evidence; show updated H/R/A and low-stock status.
- **Alternative flows:** If a supplier is missing, create it through UC-09 where authorized. If received quantities differ from expected, capture verified receipt and supporting discrepancy information; no automatic purchase order creation. Invalid or archived material, invalid precision and disallowed backdating are rejected.
- **Postconditions:** H increases by received quantity, R unchanged; movements searchable by reference. No supplier payment or accounting entry is generated.
- **Acceptance:** BR-T01/13/14; AT-01/02/03. Receive 10 pieces from zero → H/R/A = 10/0/10.

### UC-02 — Allocate material

- **Actor / permission:** FM or MA (`jobs.reserve`, `jobs.release`).
- **Trigger:** An authorized active job needs materials.
- **Preconditions:** Job active, approved requirement exists, material active, sufficient unallocated requirement and availability.
- **Main flow:** (1) Open job and review requirement, net issue, existing reservation and general availability. (2) Enter explicit reserve quantity. (3) Server validates quantity against both available stock and unallocated demand. (4) Commit reservation and audit event, without creating a physical stock movement. (5) Display readiness, unallocated quantity and current balances.
- **Alternatives:** User may explicitly choose a smaller partial reservation; system never silently changes amount. If shortage exists, display it and allow staff to arrange replenishment or revise scheduling outside IMS. To release, select existing reservation, enter positive amount up to its remaining quantity and commit authorized release. Requirement exceptions follow UC-10.
- **Postconditions:** Reservation changes R and A only. No allocation for draft or terminal job; no automatic reservation or purchase.
- **Acceptance:** BR-T02/04/05; AT-01/02. From 10/0/10, reserve 3 → 10/3/7, release 1 → 10/2/8.

### UC-03 — Issue material

- **Actor / permission:** FM or MA (`stock.issue.post`).
- **Trigger:** Material physically leaves usable stock for an active job or approved non-job purpose.
- **Preconditions:** Active material; valid active job or documented non-job purpose; positive quantity; sufficient own reservation and/or available stock; requirement limits respected.
- **Main flow:** (1) Select job and requirement or approved non-job purpose. (2) Review own remaining reservation and available quantity. (3) Enter reserved and unreserved issue lines explicitly. (4) Review and submit. (5) Server checks current balances, requirements and ownership of reservations. (6) Commit issue movement(s), consume the relevant reservation(s), update job information and audit. (7) Show current balance and issue reference.
- **Alternatives:** Reject another job's reserved quantity, excessive unreserved issue, closed job or unapproved excess requirement. For mixed reserved/unreserved issues, all lines commit together or none do. A requirement exception must already be documented and approved; it never overrides stock invariants.
- **Postconditions:** H decreases by total issued; R decreases only by the amount issued from that job's reservations. No invoice, advance payment or installation scheduling operation.
- **Acceptance:** BR-T03/05/06/12/13; AT-01–03. From 10/3/7, issue 2 reserved → 8/1/7.

### UC-04 — Return or record waste

- **Actor / permission:** FM or MA (`stock.return.post`, `stock.waste.post` as applicable).
- **Trigger:** Previously issued material is returned or unusable material is identified.
- **Main flow:** (1) Choose reusable return, in-stock damage/waste, or post-issue waste. (2) Select original issue for return/post-issue waste; select material for in-stock damage. (3) Enter quantity, reason and relevant condition/source evidence. (4) Validate disposition limits, unit, status and reserved-stock conflicts. (5) Commit the appropriate movement or disposition event with audit record. (6) Show resulting stock and job usage/waste information.
- **Variants:** Reusable return increases H, does not recreate reservation; may reference a closed job. In-stock waste decreases H once; if it conflicts with R, resolve allocation first. Post-issue waste records a disposition but does not reduce H again. A replacement issue may require approved increased job requirement. Show waste as readiness exception pending Q-06.
- **Failure:** Reject wrong issue/material, cumulative return plus waste exceeding effective original issue, unusable return, invalid precision or unresolved reservation conflict. Cut-remnant representation requires Q-01/Q-06 validation.
- **Acceptance:** BR-T07–10/18; AT-01/04/05; RBAC-T15. If 3 issued and 1 returned, at most 2 more may be disposed of; subsequent waste of 1 does not change H.

### UC-05 — Reconcile physical stock

- **Actors / permissions:** FM or MA (`counts.record`, `adjustments.request`); a distinct MA (`adjustments.approve`).
- **Trigger:** Scheduled physical count, reported discrepancy or reconciliation need.
- **Preconditions:** Authorized count; current material/stock version; identified independent approver for adjustment.
- **Main flow:** (1) Select material and capture expected H and version. (2) Record observed quantity, time, counter and notes. (3) Compute difference observed − expected; store count without changing H. (4) If nonzero, submit pending request with reason and evidence. (5) A distinct approver reviews evidence and latest committed state. (6) On approval, revalidate version, request status and final H ≥ R inside transaction; post adjustment and audit decision atomically. (7) Display posted reference and updated balance.
- **Alternatives:** Zero difference closes count without adjustment. Approver rejects → no stock effect. Stale count → obtain fresh count or documented reconciliation and reauthorization. If observed stock is below R, retain observation, resolve affected allocations and revalidate evidence before approval. Self-approval or duplicate approval cannot post additional movement.
- **Postconditions:** Count retained; request visibly pending, posted or rejected; decision traceable. No direct balance editing.
- **Acceptance:** BR-T10/11/16; AT-05/06; RBAC-T04–08. H=10, count=8, R=0: recording/requesting leaves H=10; approved −2 adjustment produces H=8.

### UC-06 — Review stock status

- **Actors / permissions:** FM/MA/SV/OV with `materials.read` and `stock.balance.read`; full movements require `stock.movements.read`; dashboard requires `reports.read`.
- **Trigger:** User needs stock availability or an operational decision.
- **Main flow:** (1) Open authorized stock lookup or dashboard. (2) Search/filter materials by code/name/category and status as allowed. (3) Display H/R/A with units and low-stock indicator. (4) Authorized users drill into movement history, job readiness or shortage information and review relevant references. (5) Refresh after postings or when needed.
- **Alternatives:** OV sees only approved lookup fields, not supplier contacts, job details, full history or reports. Unconfigured thresholds shown distinctly; low stock when A ≤ configured threshold. Readiness is not a delivery promise. No unlike-unit aggregate.
- **Postconditions:** No inventory mutation; user has current committed, scoped information.
- **Acceptance:** BR-T17; AT-08; RBAC-T09/10. H=4, R=2, threshold=2 → A=2 and flag.

### UC-07 — Manage accounts

- **Actor / permissions:** SA with relevant `users.*` grant; authorized company owner approves business-role assignments.
- **Main flow:** (1) Select create, activate/deactivate, assign/revoke predefined role or recover account. (2) Enter approved named identity/metadata and authorization reference where applicable. (3) Validate status, scope and privilege rules. (4) Commit account/role changes; enforce subsequent-request revocation and audit actor, target, timestamp and before/after state. (5) For recovery use approved one-time mechanism or controlled temporary credential requiring change; invalidate affected sessions.
- **Alternatives:** Reject routine self-assignment/removal of privileged roles, self-deactivation, removal of last active SA, unauthorized recovery or unapproved business grant. Use controlled recovery for lockout; no public registration or shared accounts. Do not disclose or log passwords or reset tokens.
- **Postconditions:** Effective roles govern future protected operations; historical transaction authors remain identifiable. SA has no stock access by default.
- **Acceptance:** RBAC-T10–12/16/17/19/20/22; FR-AUTH-03/04.

## 5. Supporting use cases

### UC-08 — Authenticate and end session

**Actor:** Named staff. **Precondition:** Account provisioned through UC-07. Enter credentials through approved login flow; server verifies active account, establishes secure authenticated session and exposes only permitted navigation. Invalid credentials or disabled accounts are denied without unnecessary disclosure. An active user may change their own password through approved workflow; sign-out invalidates applicable session. A later request checks current status/grants. Recovery is UC-07, not a public administrative bypass. **Postcondition:** Valid scoped session or no session. **Tests:** FR-AUTH-01/02, RBAC-T01/12/19, AT-06.

### UC-09 — Maintain catalogue and suppliers

**Actor:** FM/MA with applicable `materials.create/update/archive`, `catalogue.configure`, `suppliers.create/update/archive` permissions. Select create/update/archive, enter approved code/name/category/unit/precision/threshold or supplier reference/details, validate and commit master-data change with audit. Reject duplicate code, unsupported precision, unsafe reinterpretation of historical units or archive when H/R nonzero or unresolved transaction remains. Supplier archiving retains receipt history. Used units cannot be deleted or silently changed; no automatic unit conversions. **Postcondition:** Current catalogue and history consistent; archived materials excluded from routine new transactions. **Tests:** FR-MAT-01–04, FR-SUP-01, FR-ADM-01, BR-T14, AT-08.

### UC-10 — Create, activate and maintain job

**Actor:** FM/MA (`jobs.create`, `jobs.update`, `jobs.activate`; `jobs.exception.approve` for MA). Create draft using unique job card reference, optional description and planned date; add positive requirements in approved units. Confirm authorized business step (quotation/payment handled externally), activate, and display readiness. Update requirements subject to committed quantity constraints. Reject duplicate reference and unsupported state changes. If reducing requirements below commitments, release excess reservations first or obtain documented management exception, with distinct approver pending Q-03/Q-05. No exception allows negative availability or over-disposition. **Postcondition:** Draft or active job and auditable requirements; activation alone changes no stock. **Tests:** FR-JOB-01/02/05, BR-02–04/14, RBAC-T14.

### UC-11 — Complete or cancel job

**Actor:** FM/MA (`jobs.close`; `jobs.exception.approve` if exception required). Review remaining requirements, issues, returns, waste and open exceptions; select completion or cancellation with required reason (and accepted discrepancy where applicable). Resolve required exceptions before closure. Commit terminal status and release all outstanding reservations atomically; retain all prior movements. Draft cancellation is permitted; no new allocation or issue for closed jobs. Cancellation does not return issued material automatically; use UC-04 for verified returns/waste or UC-13 for corrections. Reopening deferred. **Postcondition:** Completed/Cancelled job with R cleared for that job. **Tests:** AT-07, BR-T15, RBAC-T14/15.

### UC-12 — Prepare and approve opening stock

**Actors:** FM/MA (`opening.prepare`), distinct MA (`opening.approve`, proposed). Confirm count baseline, approved material mapping, base units, unique opening identity and company sign-off. Prepare manual entry or validated spreadsheet preview if optional bulk import implemented. Review quantity/code/unit errors; reject invalid batch before stock commit. Independent approver validates current migration state and approved source, commits opening movements and audit atomically; duplicate baseline identity cannot post twice. No direct balance overwrite or unverified historical reconstruction. Opening quantities of zero may be represented without zero-quantity movement; record approved baseline evidence. **Postcondition:** Reconciled opening ledger or no posting. **Tests:** AT-09, BR-09/15, BR-T01/13/14, RBAC-T18. Q-07 and sign-off block live migration.

### UC-13 — Correct posted transactions

**Actors:** FM/MA (`stock.correction.request`); distinct MA (`stock.correction.approve`). Locate original posted event, identify error and proposed compensating effect, supply reason/reference. Submit pending request. Reviewer checks original event and dependencies (reservation, issue, return, disposition, job state), authorization and current stock; on approval post compensation and audit in one transaction, linking original and correction. Reject, or return for reconciliation when dependencies/invariants fail. Never delete/overwrite original; never automatically recreate reservation on terminal job. Exact correction event types and dependency mechanics belong to domain design. **Postcondition:** Original record preserved, traceable correction or no stock effect. **Tests:** FR-STK-07/08, BR-08/15, BR-T18, RBAC-T13.

### UC-14 — Review reports and audit evidence

**Actors:** MA/FM/SV (`reports.read`), MA/FM (`reports.export` if implemented), MA (`audit.business.read`), SA (`audit.security.read`). Select authorized report (balances, movements, job usage, discrepancies), filters and period. Show units and current/as-of meaning; reconcile totals to ledger; do not use current reservations as historical values. Optional trend report groups comparable materials/units. Optional export matches authorized filters and prevents formula injection. Audit review exposes only business or security scope granted; actors and evidence retained, secrets omitted; no audit mutation. **Postcondition:** Read-only report or controlled export; no balance changes. **Tests:** FR-RPT-01–04, FR-AUD-01/02, AT-08/09, RBAC-T09/10/22.

## 6. Integrated workflows

### 6.1 Job fulfillment and material readiness

```mermaid
flowchart TD
    A[Approved external job card] --> B[Create draft and requirements]
    B --> C[Activate job]
    C --> D[Review requirements and availability]
    D --> E{Enough available?}
    E -->|Yes| F[Reserve explicit quantity]
    E -->|No| G[Show shortage; consider partial allocation]
    G --> H[Manager coordinates replenishment outside IMS]
    H --> I[Receive verified delivery]
    I --> D
    G -->|Partial allocation chosen| F
    F --> J[Issue verified materials]
    J --> K[Record applicable return or waste]
    K --> L{Usage and exceptions reconciled?}
    L -->|No| D
    L -->|Yes| M[Complete job and release remaining reservations]
```

Cancellation can occur from draft or active state through UC-11. Reserved material remains physically on hand until issued. Direct unreserved issue is allowed under UC-03; reservations are not mandatory for every issue. Procurement and installation scheduling decisions remain outside IMS.

### 6.2 Reconciliation and independent approval

```mermaid
flowchart TD
    A[Capture expected stock and version] --> B[Record physical count]
    B --> C{Difference?}
    C -->|Zero| D[Retain count; no movement]
    C -->|Nonzero| E[Submit adjustment request]
    E --> F[Distinct management approver reviews]
    F --> G{Reject?}
    G -->|Yes| H[Reject; ledger unchanged]
    G -->|No| I{Current evidence and stock constraints valid?}
    I -->|No| J[Recount or resolve allocation conflict]
    J --> E
    I -->|Yes| K[Approve and post atomically]
    K --> L[Updated stock and audit reference]
```

## 7. End-to-end UAT scenarios

Each scenario starts from independent synthetic data unless stated. The existing AT, BR-T and RBAC-T tests remain authoritative; these workflows compose them rather than replacing them.

| Scenario | Actor sequence and action | Observable expected outcome | Trace |
|---|---|---|---|
| WF-01 Normal job | FM receives 10 motors, creates active job requiring 3, reserves 3, issues 3, returns 1, reviews usage and closes with approved reconciliation of remaining requirement if needed | 10/0/10 → 10/3/7 → 7/0/7 → 8/0/8; net issued 2, job history intact | UC-01–04, 10–11; AT-01/07 |
| WF-02 Shortage | Job A reserves 3 of 10; Job B requests 8 unreserved | Reject; 10/3/7 unchanged; user can explicitly revise quantity | UC-02/03; AT-02, BR-T05 |
| WF-03 Waste | Issue 3; return 1; record post-issue waste 1; attempt return 2 more | First return increases H once; waste does not decrease H; excess return rejected | UC-04; AT-04 |
| WF-04 Count approval | FM records count 8 versus H=10; submits −2; distinct MA approves valid pending request | H=10 until approval; H=8 after exactly one adjustment | UC-05; AT-05/06 |
| WF-05 Stale count | Count at H=10; receipt 2 before approval | No stale approval; reconcile and reauthorize | UC-01/05; BR-T11 |
| WF-06 Cancellation | Active job with 3 reserved and prior issue; cancel with reason | Remaining reservation released; issued stock not automatically returned | UC-11; AT-07 |
| WF-07 Access and revocation | SV attempts direct posting; FM loses role before later request; SA attempts business report without business role | All unauthorized requests denied, no mutations or leaked data | UC-06–08; AT-06 |
| WF-08 Migration | Invalid opening batch; correct and obtain approved baseline; retry same operation | Invalid batch posts nothing; approved baseline posts once | UC-12; AT-09 |
| WF-09 Concurrent posting | Two operators each issue 6 against 10 available | At most one succeeds; no negative stock; failed operation leaves no partial posting | UC-03; AT-03 |
| WF-10 Traceability | MA reviews issue, related return/waste, adjustment and correction | Original references, actors, reasons and audit trail available; report reconciles | UC-13/14; AT-04/08 |

## 8. Open decisions and design handoff

| Pending decision | Affected use cases | Consequence |
|---|---|---|
| Q-01 / Q-02: actual units, precision and locations | UC-01–06, 09, 12 | Final domain and database scope |
| Q-03: edit rights, approvals, user administration | All; especially UC-05, 07, 12, 13 | Company authorization before production |
| Q-04 / Q-05: job card, activation, reservations and closure | UC-02/03/10/11 | Lifecycle and requirement exception rules |
| Q-06: remnants, damaged stock, post-issue waste and readiness | UC-04/05/10/11 | Disposition and replacement behavior |
| Q-07 / Q-08: opening baseline, delivery references | UC-01/12 | Migration and receiving data |
| Q-09 / Q-10: reports, thresholds and usage conditions | UC-06/14 | Screens, report acceptance and performance targets |
| Q-11 / Q-12: hosting/ownership, dates, deferred scope | UC-01/07/12/14 and all operational access | Release and handover decisions |

Resolve schema-blocking questions before finalizing the physical ERD. In the meantime, the proposed defaults support an isolated synthetic-data prototype. The next document is `../architecture/system-architecture.md`, followed by the domain model, database design and API contracts. Keep the requirement, rule, permission and use-case IDs in development issues and tests. Do not claim any scenario has passed until implemented and executed.

## Revision history

| Version | Date | Change |
|---|---|---|
| 0.1.0 | 2026-11-30 | Initial use-case elaboration, shared failure contract and UAT workflows |
