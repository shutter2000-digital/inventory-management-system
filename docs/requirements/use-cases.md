# IMS — Use Cases and Operational Workflows

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Company workflows reconciled with Gate 1 and planned release behavior\
**Canonical path:** `docs/requirements/use-cases.md`  
**Related documents:** [SRS](SRS.md), [Inventory business rules](business-rules.md), [Roles and permissions](roles-and-permissions.md)

## 1. Purpose and conventions

This specification elaborates the seven use cases in SRS section 7 without renumbering them, and adds supporting use cases UC-08–UC-14 to cover the remaining MVP requirements. It defines observable actor interactions, expected outcomes and exception handling, not screen layouts, API endpoints or database tables. It is intended to guide design, development and user acceptance testing (UAT). The SRS controls scope; the business rules control inventory invariants; the roles document controls permission grants. A workflow cannot bypass any of those controls.

The [decision register](company-validation.md) records company requirements and remaining workflow choices. Gate 1 includes the catalogue, verified manual opening, receipts and scoped stock reads. Backend draft jobs (IMS-019), reservations (IMS-020), confirmed runtime activation (Q-04/Q-05, [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md)) and source-aware stock issues (IMS-021, [ADR-021](../adr/021-source-aware-stock-issues.md)) and verified reusable returns (IMS-022) are implemented. Job completion/cancellation (IMS-023), job/issue UI (IMS-024/025), reconciliation, reporting and audit read workflows remain planned.

**Actors.** MA = Management Approver, FM = Factory Manager, SK = Storekeeper or designated Assistant Manager, SUP = Production/Site Supervisor, SA = System Administrator. SK and SUP require the company-target [role scopes](roles-and-permissions.md#3-company-responsibilities). Gate 1 Staff Viewer and Operational Viewer are engineering bundles. Independent approval applies with combined roles.

**Notation:** H = usable on-hand stock; R = remaining active reservations; A = H − R. Quantities are in the material's approved base unit. All numerical examples are synthetic.

## 2. Use-case catalogue

| ID | Use case | Primary actor(s) | MVP priority | Requirement trace |
|---|---|---|---|---|
| UC-01 | Receive stock | FM / authorized SK | Must | FR-STK-01/03/08, FR-SUP-01 |
| UC-02 | Allocate material | FM | Must | FR-JOB-02/03/05 |
| UC-03 | Issue material | FM / authorized SK | Must | FR-STK-02/08, FR-JOB-04 |
| UC-04 | Return or record waste | FM / authorized SK, Director for write-off | Must | FR-STK-05/06/08 |
| UC-05 | Reconcile physical stock | FM / MA; distinct MA approver | Must | FR-REC-01–04 |
| UC-06 | Review stock status | MA / FM, restricted SUP | Must | FR-STK-03/04, FR-RPT-01/02 |
| UC-07 | Manage accounts | SA | Must | FR-AUTH-03/04, FR-AUD-01/02 |
| UC-08 | Authenticate and end session | Named staff | Must | FR-AUTH-01/02 |
| UC-09 | Maintain catalogue and suppliers | FM / MA | Must | FR-MAT-01–04, FR-SUP-01, FR-ADM-01 |
| UC-10 | Create, activate and maintain job | FM sign-off, authorized requirement preparation | Must | FR-JOB-01/02/05 |
| UC-11 | Complete or cancel job | FM / MA | Must | FR-JOB-06 |
| UC-12 | Prepare and approve opening stock | FM / authorized SK and distinct Director | Must, bulk preview optional | FR-IMP-01/02 |
| UC-13 | Correct posted transactions | FM / MA; distinct MA approver | Must | FR-STK-07/08, FR-AUD-01 |
| UC-14 | Review reports and audit evidence | MA / FM for reports, separate audit scopes | Must, output priority pending | FR-RPT-02–04, FR-AUD-01/02 |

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
| Distinct operation repeats delivery evidence | Apply the reviewed Q-08 duplicate policy at the supplier scope. |
| Unknown outcome after network interruption | Recover/retry the same operation ID and unchanged payload before permitting a new posting. |
| Concurrent conflicting updates | Serialize or detect and safely retry; revalidate within transaction; preserve H ≥ R ≥ 0. |
| Internal failure | Roll back business mutation; show safe error; log sanitized diagnostic context. |

The UI may hide inaccessible actions and explain disabled actions, but direct API attempts must be subject to the same rules. The roles specification defines HTTP response conventions; concrete contracts belong to API design. Failed business postings must not produce a successful transaction record; security/audit diagnostics may still be retained.

## 4. Core use cases (SRS UC-01–UC-07)

### UC-01 — Receive stock

FM or authorized SK verifies the usable quantity actually received and converts to each material's configured base unit. Select active materials with established opening and the applicable active supplier. Record the delivery note or invoice reference and a written reason for a genuine supplier-less emergency purchase. Storekeeper needs the reviewed role before provisioning.

Review lines and submit using one operation ID. Recheck inputs and authorization under lock. New postings use the current Colombo date until Q-12 changes it. A new operation with repeated delivery evidence follows the reviewed Q-08 warning/block policy. Same-key recovery uses the original lawful result. Commit all movements and evidence, then show only permitted balances and receipt details. H increases by accepted quantity. R stays unchanged. Covers BR-T01/13/14/20/21 and AT-01/02/03.

### UC-02 — Allocate material

FM reviews the confirmed job, requirement version and proposed automatic maximum allocation plan (`min(required, available)`, `Q05-D2`). Reserve immediately with UC-10 via atomic activation (`Q05-D1`), which validates live availability and strict `stock_positions.version` under lock, rejects deliberate under-allocation or stale previews (`409 job.staleAllocationPlan`), shows shortages and commits without a separate awaiting-allocation state. Newly received stock stays generally available until explicitly allocated (`Q05-D4`).

Authorized later reserve/release requires an active job, explicit quantity, affected job/material, reason for release/reallocation and durable events. Only R and A change. Example path H/R/A 10/0/10 → 10/3/7 after allocation of 3 → 10/2/8 after release of 1. Covers BR-T02/04/05/19 and AT-01/03.

### UC-03 — Issue material

- **Actor and permission.** Authorized FM or SK with `stock.issue.post` in the reviewed target role.
- **Trigger:** Material physically leaves usable stock for an active job or approved non-job purpose.
- **Preconditions:** Active material; valid active job or documented non-job purpose; positive quantity; sufficient own reservation and/or available stock; requirement limits respected.
- **Main flow:** (1) Select job and requirement or approved non-job purpose. (2) Review own remaining reservation and available quantity. (3) Enter reserved and unreserved issue lines explicitly. (4) Review and submit. (5) Server checks current balances, requirements and ownership of reservations. (6) Commit issue movement(s), consume the relevant reservation(s), update job information and audit. (7) Show current balance and issue reference.
- **Alternatives:** Reject another job's reserved quantity, excessive unreserved issue, closed job or unapproved excess requirement. For mixed reserved/unreserved issues, all lines commit together or none do. A requirement exception must already be documented and approved; it never overrides stock invariants.
- **Postconditions.** H falls by total issued and R falls only by that job's reserved portion. Capture the issue reference for an authorized printable slip if prioritized. Keep installation scheduling and payment external.
- **Acceptance:** BR-T03/05/06/12/13; AT-01–03. From 10/3/7, issue 2 reserved → 8/1/7.

### UC-04 — Return or record waste

- Authorized FM/SK returns verified usable material to general stock linked to its original issue, including on terminal jobs. Physically verify continuous usable remnants of guide rails, bottom bars and slats under the 1.00 m guidance and record aggregate usable lengths. No new job reservation is created.
- For in-stock damage, request a controlled Director-approved write-off with evidence and reason. The proposed conservative rule requires an independent actor. Resolve allocation conflicts, recheck H/R at commit and deduct once upon valid approval.
- Link post-issue waste to original issue and job. Validate effective issue capacity against cumulative returns plus waste under lock. Waste after issue has no second physical deduction. Preserve original BOM and approved changes, with separate bound authority for replacement or overrun. Keep unsupported approval cases disabled until Q-06 is reviewed.

Covers BR-T07–10/18, AT-01/04/05 and RBAC-T15/25.

### UC-05 — Reconcile physical stock

- **Actors / permissions:** FM or MA (`counts.record`, `adjustments.request`); a distinct MA (`adjustments.approve`).
- **Trigger.** Quarterly full count, monthly high-value spot check or reconciliation need.
- **Preconditions:** Authorized count; current material/stock version; identified independent approver for adjustment.
- **Main flow:** (1) Select material and capture expected H and version. (2) Record observed quantity, time, counter and notes. (3) Compute difference observed − expected; store count without changing H. (4) If nonzero, submit pending request with reason and evidence. (5) A distinct approver reviews evidence and latest committed state. (6) On approval, revalidate version, request status and final H ≥ R inside transaction; post adjustment and audit decision atomically. (7) Display posted reference and updated balance.
- **Alternatives:** Zero difference closes count without adjustment. Approver rejects → no stock effect. Stale count → obtain fresh count or documented reconciliation and reauthorization. If observed stock is below R, retain observation, resolve affected allocations and revalidate evidence before approval. Self-approval or duplicate approval cannot post additional movement.
- **Postconditions:** Count retained; request visibly pending, posted or rejected; decision traceable. No direct balance editing.
- **Acceptance:** BR-T10/11/16; AT-05/06; RBAC-T04–08. H=10, count=8, R=0: recording/requesting leaves H=10; approved −2 adjustment produces H=8.

### UC-06 — Review stock status

MA/FM review authorized H/R/A and movement details. SUP uses allowlisted availability and approved job allocation. Exact fields and job scope await Q-03. No supplier, unrestricted history, report or audit access for SUP. Gate 1 Operational Viewer receives active code, name, unit and availability only. Flag low when A ≤ configured threshold and keep pending opening and missing thresholds distinct. Covers BR-T17, AT-08 and RBAC-T09/10/23.

### UC-07 — Manage accounts

- **Actor / permissions:** SA with relevant `users.*` grant; authorized company owner approves business-role assignments.
- **Main flow:** (1) Select create, activate/deactivate, assign/revoke predefined role or recover account. (2) Enter approved named identity/metadata and authorization reference where applicable. (3) Validate status, scope and privilege rules. (4) Commit account/role changes; enforce subsequent-request revocation and audit actor, target, timestamp and before/after state. (5) For recovery use approved one-time mechanism or controlled temporary credential requiring change; invalidate affected sessions.
- **Alternatives:** Reject routine self-assignment/removal of privileged roles, self-deactivation, removal of last active SA, unauthorized recovery or unapproved business grant. Use controlled recovery for lockout; no public registration or shared accounts. Do not disclose or log passwords or reset tokens.
- **Postconditions:** Effective roles govern future protected operations; historical transaction authors remain identifiable. SA has no stock access by default.
- **Acceptance:** RBAC-T10–12/16/17/19/20/22; FR-AUTH-03/04.

## 5. Supporting use cases

### UC-08 — Authenticate and end session

Named staff authenticate and receive permitted navigation. On sign-out invalidate the applicable session and clear prior-account data and pending form context from shared views. The next user signs in with their own account. Operation recovery remains with the authorized original actor. Verify invalid credentials, grants and account switching in AT-06 and RBAC-T01/12/19.

### UC-09 — Maintain catalogue and suppliers

FM/MA maintain the approved Q-01 catalogue profile and Q-08 supplier fields. Storekeeper maintenance needs scoped delegation. Validate unique material codes by meaningful specification, approved base unit/precision and authorized threshold edits. Preserve historical quantities and archived supplier/material references. Supplier contacts are restricted. Covers FR-MAT-01–04, FR-SUP-01 and FR-ADM-01.

### UC-10 — Create, activate and maintain job

After external measurement, quote, acceptance and advance, create draft using unique external job reference and short title. Estimator, FM or authorized delegated staff prepares exact requirements (`Q04-D1`). FM signs off digitally (may approve a self-prepared draft per `Q04-D2`; optional external signed reference per `Q04-D3`) to freeze the first approved BOM and activate atomically with maximum eligible initial allocation (`Q05-D1`–`D3`). Later attributable revisions preserve commitments. Excess issue, replacement or reduction below commitments needs reviewed bounded authorization. Covers FR-JOB-01–05 and BR-T19.

### UC-11 — Complete or cancel job

FM authorizes ordinary completion digitally after installation and customer handover based on supervisor confirmation (Director approval and external signed handover document are not mandatory, `Q04-D4`; implemented in IMS-023), or an authorized actor records a cancellation reason. Reconcile issues, waste, returns and open exceptions before transition. Atomically release unused reservations (`Q05-D6`) and preserve prior issues. Explicitly record any return or waste under UC-04. Terminal jobs deny new issue or allocation. Unsupported exceptions stay disabled. Covers FR-JOB-06, AT-07 and BR-T15.

### UC-12 — Prepare and approve opening stock

FM or authorized SK prepares manual opening from the full physical count with signed count-sheet references. Group categories within 100 lines and 128 KiB, with traceable evidence for split batches. A distinct Director approves each batch atomically, including on mobile. Establish once, preserve verified zero vs pending and distinguish observation, effective and recorded dates. Optional import only prepares validated drafts. Company confirms a first-of-month cutover after readiness. Covers AT-09, BR-09/15 and RBAC-T18.

### UC-13 — Correct posted transactions

**Actors:** FM/MA (`stock.correction.request`); distinct MA (`stock.correction.approve`). Locate original posted event, identify error and proposed compensating effect, supply reason/reference. Submit pending request. Reviewer checks original event and dependencies (reservation, issue, return, disposition, job state), authorization and current stock; on approval post compensation and audit in one transaction, linking original and correction. Reject, or return for reconciliation when dependencies/invariants fail. Never delete/overwrite original; never automatically recreate reservation on terminal job. Exact correction event types and dependency mechanics belong to domain design. **Postcondition:** Original record preserved, traceable correction or no stock effect. **Tests:** FR-STK-07/08, BR-08/15, BR-T18, RBAC-T13.

### UC-14 — Review reports and audit evidence

MA and FM see the eight FR-RPT-02 report areas, starting with current stock and date ranges. Show units, shortage and original BOM/revisions versus issues, returns and waste. Historical A needs matching effective-date H/R streams and an agreed recorded cutoff. Q-09 sets CSV/PDF/print and period priorities. Output follows the same authorized data filters and safe CSV formatting. Use distinct audit scopes. Business audit remains proposed Management-only while Q-03f is open. Security audit is designated-admin scope. Covers FR-RPT-01–04, FR-AUD-01/02, AT-08 and RBAC-T22.

## 6. Integrated workflows

### 6.1 Job fulfillment and material readiness

The confirmed atomic activation interaction (`Q05-D1`–`D5`) commits BOM sign-off, activation and maximum eligible initial allocation together.

```mermaid
flowchart TD
    A[Confirmed external job] --> B[Prepare exact requirements]
    B --> C[Factory Manager reviews BOM and allocation]
    C --> D[Commit sign-off, activation and available reservation]
    D --> E[Show shortages and reserved coverage]
    E --> F[Issue as needed including installation]
    E --> G[Factory Manager reviews priority or replenishment]
    G --> E
    F --> H[Record returns or approved waste]
    H --> I[Verify handover and reconcile use]
    I --> J[Complete and release remaining reservations]
```

Cancellation releases unused reservations through UC-11. Non-job issues retain approved internal purposes.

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
| WF-01 Normal job | FM receives 10 synthetic units, signs off a job for 3 and activates through reviewed allocation, issues 3, returns 1 and reconciles after handover | 10/0/10 → 10/3/7 → 7/0/7 → 8/0/8, original BOM and job history retained | UC-01–04, 10–11, AT-01/07 |
| WF-02 Shortage | Job A reserves 3 of 10; Job B requests 8 unreserved | Reject; 10/3/7 unchanged; user can explicitly revise quantity | UC-02/03; AT-02, BR-T05 |
| WF-03 Waste | Issue 3; return 1; record post-issue waste 1; attempt return 2 more | First return increases H once; waste does not decrease H; excess return rejected | UC-04; AT-04 |
| WF-04 Count approval | FM records count 8 versus H=10; submits −2; distinct MA approves valid pending request | H=10 until approval; H=8 after exactly one adjustment | UC-05; AT-05/06 |
| WF-05 Stale count | Count at H=10; receipt 2 before approval | No stale approval; reconcile and reauthorize | UC-01/05; BR-T11 |
| WF-06 Cancellation | Active job with 3 reserved and prior issue; cancel with reason | Remaining reservation released; issued stock not automatically returned | UC-11; AT-07 |
| WF-07 Access and revocation | SUP tries posting and supplier or unrelated job detail. SK posts and retries, then loses grant. SA tries business report without grant | Only scoped fields/actions allowed. Revocation hides old result | UC-06–08, AT-06 |
| WF-08 Migration | Invalid opening batch; correct and obtain approved baseline; retry same operation | Invalid batch posts nothing; approved baseline posts once | UC-12; AT-09 |
| WF-09 Concurrent posting | Two operators each issue 6 against 10 available | At most one succeeds; no negative stock; failed operation leaves no partial posting | UC-03; AT-03 |
| WF-10 Traceability | MA reviews issue, related return/waste, adjustment and correction | Original references, actors, reasons and audit trail available; report reconciles | UC-13/14; AT-04/08 |
| WF-11 Partial activation | Approved demand exceeds live A, or competing allocation changes preview | Partial reservation and shortage commit together through reviewed path. Stale action does not activate job | Q-05, UC-02/10 |
| WF-12 Opening mobile and shared sign-out | Authorized SK prepares a split category batch, Director reviews on smartphone, store users switch named accounts | Acted-on batches are attributable, verified zero stays distinct and previous user data is inaccessible | Q-07/10, UC-08/12 |
| WF-13 Receipt evidence and dates | Retry committed key, then submit new operation with repeated evidence or disallowed date | Original lawful replay is preserved. New requests apply reviewed controls without partial effects | Q-08/12, UC-01 |
| WF-14 Write-off and printed evidence | Attempt unapproved write-off, then independently approve valid evidence. Print authorized slip/summary if prioritized | Only approved write-off changes stock. Printed fields reflect authorized record scope | Q-06/09/10, UC-03/04/14 |

## 8. Open policies and verification handoff

Use the [company questionnaire](company-validation.md#company-follow-up-questionnaire) for exact role scopes, sign-off/reservation interaction, write-off/waste authority, closure evidence, duplicate/dating rules and output priorities. Verify devices, training, opening and operating ownership through UAT and deployment. The [Gate 1 record](../testing/gate-1.md) supplies historical evidence. New scenarios need their own execution.

## Revision history

| Version | Date | Change |
|---|---|---|
| 0.1.0 | 2026-11-30 | Initial use-case elaboration, shared failure contract and UAT workflows |
| 0.2.0 | 2026-12-06 | Reconciled company roles, stock and job workflows, reporting and UAT scenarios. |
