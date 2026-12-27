# IMS — Roles and Permissions

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Company responsibilities reconciled with the Gate 1 authorization catalogue\
**Canonical path:** `docs/requirements/roles-and-permissions.md`  
**Related documents:** [SRS.md](SRS.md), [business-rules.md](business-rules.md)

## 1. Purpose and authority

This document elaborates SRS section 3 and FR-AUTH-01–04, FR-AUD-01/02, FR-REC-01–04, FR-ADM-01 and BR-15. Coordinate changes to company scope, enforcement and tests. The [company decision register](company-validation.md#q-03--responsibilities-and-authority) records evidence and open policies.

Section 3 describes the company access target. Section 4 records the tested Gate 1 bundle definitions, including keys whose endpoints remain planned. Changes to seeds, response scopes and frontend capability checks require the reviewed [role follow-up](../planning/development-backlog.md#proposed-follow-up-issues).

## 2. Authorization model

Use server-enforced role-based access control with action-specific permissions. Each person uses one named account with approved roles. Use stable permission identifiers and enforce resource and field scope at application and API boundaries. Predefined bundles remain the model.

A role name never overrides a business invariant. Effective permissions are the union of the user's active role grants, subject to account status, resource state, independent approval requirements and applicable data restrictions. Deny by default. Unauthenticated or disabled users have no business permissions. Even a user with both Factory Manager and Management Approver roles cannot approve their own adjustment request. System administrators do not automatically inherit business access.

## 3. Company responsibilities

The table describes the company target. Authority still depends on the implemented action and applicable reviewed policy.

| Responsibility | Authorized scope | Boundaries and open policies |
|---|---|---|
| Management Approver (Directors and General Manager) | Inventory oversight, reports and supplier contacts. Authorized Directors independently approve opening and count adjustments and approve applicable write-off/wastage. Two Working Directors provide coverage. | Review exact exceptional authority and maintain distinct requester/approver. Scope business audit to Management pending RP-D04. |
| Factory Manager | Maintain materials, suppliers and thresholds, post routine stock, prepare opening, sign off BOM, set allocation priority, release/reallocate and see contacts/reports. | Applicable overrun authority awaits Q-06 policy. No automatic security audit or opening/count approval. Business audit access is disputed between Q-03 and Q-09. |
| Storekeeper / designated Assistant Manager | Routine verified receipt and issue. Authorized returns, opening preparation and supervised maintenance. | Use a proposed narrow role and minimal supplier selection. Review delegation, contacts and reports before adding grants. No approval, priority, override or audit by default. |
| Production / Site Supervisor | Read-only approved stock availability and job allocation. | The company label “Staff Viewer” differs from the broad Gate 1 bundle. Use the restricted stock projection as a starting point and add scoped job reads. Deny supplier, history, reports, audit and posting. |
| Workshop workers / technicians | Physical activities recorded through authorized operators. | No individual system accounts required. |
| System Administrator | Managing Director or designated IT consultant manages named accounts, roles and resets, with scoped security audit. | Separate business grants. Named privileged access and controlled recovery. |

Combine legitimate role grants and enforce resource scope and independent actors on the resulting action. Shared workstations use distinct named accounts. Clear account-specific state on sign-out or switching. Any approved physical performer field remains separate from the authenticated posting actor.

IMS-030 requirement reduction submission requires the Factory Manager role plus `jobs.exception.request`, `jobs.activate` and `jobs.read`. A requester can read their own evidence. A Director with `jobs.exception.approve`, `controls.director.decide` and `jobs.read` can read the evidence and decide a request submitted by another staff member. These grants also apply when recovering or replaying a decision.

## 4. Permission catalogue and role matrix

**Gate 1 catalogue.** Y means granted, — means absent. M = `MANAGEMENT_APPROVER`, F = `FACTORY_MANAGER`, S = `STAFF_VIEWER`, O = `OPERATIONAL_VIEWER`, A = `SYSTEM_ADMIN`. The contract test compares these exact keys, descriptions and grants to the seeded definitions. Handler and resource checks further restrict access. A key may be present while its endpoint remains planned.

IMS-019 uses the existing standard `jobs.read` grant for draft list/detail/history. Draft mutations and recovery also require their corresponding create/update permission. IMS-020 uses `jobs.read` for reservation/event reads (disclosing `currentAvailable` only with standard `stock.balance.read` + `materials.read` scope), `jobs.read` + standard `stock.balance.read` + `materials.read` for read-only draft allocation previews, `jobs.reserve` + `jobs.read` for active-job allocation, `jobs.release` + `jobs.read` for explicit release, and `jobs.release` + `jobs.reserve` + `jobs.read` for atomic two-job reallocation. Confirmed runtime activation (`POST /api/v1/jobs/{id}/activate`, [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md)) requires `jobs.activate` + `jobs.reserve` + `jobs.read`; self-prepared BOM activation is permitted (`Q04-D2`), while preparation authority (`jobs.create` / `jobs.update`) never implies `jobs.activate`. IMS-021 (`POST /api/v1/stock/issues`, [ADR-021](../adr/021-source-aware-stock-issues.md)) requires `stock.issue.post` + standard balance/movement read scope, plus live `jobs.read` whenever any issue line is job-linked (`reserved` or `unreservedJob`), including on replay and `GET /operations/{id}` recovery; `GET /stock/movements?jobId=...` requires `jobs.read` and movement/posting reads redact job identifiers, consumed-reservation links and job-bearing `issueReference` without `jobs.read`. In the synthetic Gate 1 role matrix, both `MANAGEMENT_APPROVER` and `FACTORY_MANAGER` carry `jobs.activate`; final company role reconciliation (Storekeeper/Supervisor) remains open under Q-03.

### 4.1 Identity and administration

| Permission key | Authorized action | M | F | S | O | A |
|---|---|:---:|:---:|:---:|:---:|:---:|
| `users.read` | View account administration metadata | — | — | — | — | Y |
| `users.create` | Create a named account | — | — | — | — | Y |
| `users.status.manage` | Activate/deactivate accounts | — | — | — | — | Y |
| `users.roles.assign` | Assign/revoke approved predefined roles | — | — | — | — | Y |
| `users.password.reset` | Initiate controlled password recovery | — | — | — | — | Y |
| `audit.security.read` | Review account, role and authentication-related audit records | — | — | — | — | Y |

Every active authenticated account may view its own account summary, change its own password through the approved credential workflow and sign out. These self-service operations do not confer access to other accounts. Recovery of a locked or lost administrator account follows the company-approved recovery procedure, not public registration or an unaudited bypass.

### 4.2 Materials, categories, units and suppliers

| Permission key | Authorized action | M | F | S | O | A |
|---|---|:---:|:---:|:---:|:---:|:---:|
| `materials.read` | View material catalogue; limited fields for O | Y | Y | Y | Y | — |
| `materials.create` | Create materials | Y | Y | — | — | — |
| `materials.update` | Update permitted master data, precision and thresholds subject to BR-07/12 | Y | Y | — | — | — |
| `materials.archive` | Archive eligible materials subject to FR-MAT-04 | Y | Y | — | — | — |
| `catalogue.configure` | Manage approved categories and units (FR-ADM-01) | Y | Y | — | — | — |
| `suppliers.read` | View supplier records and approved contact details | Y | Y | Y | — | — |
| `suppliers.create` | Create supplier records | Y | Y | — | — | — |
| `suppliers.update` | Update supplier details | Y | Y | — | — | — |
| `suppliers.archive` | Archive suppliers while retaining historical references | Y | Y | — | — | — |

### 4.3 Stock, jobs and allocation

| Permission key | Authorized action | M | F | S | O | A |
|---|---|:---:|:---:|:---:|:---:|:---:|
| `stock.balance.read` | View on-hand, reserved, available and low-stock status | Y | Y | Y | Y | — |
| `stock.movements.read` | View full movement history and supporting references | Y | Y | Y | — | — |
| `stock.receipt.post` | Post verified receipt | Y | Y | — | — | — |
| `stock.issue.post` | Post reserved/unreserved issue, including approved non-job purpose | Y | Y | — | — | — |
| `stock.return.post` | Post verified reusable return linked to original issue | Y | Y | — | — | — |
| `stock.waste.post` | Record in-stock damage or post-issue waste | Y | Y | — | — | — |
| `stock.writeoff.request` | Submit verified in-stock write-off requests within standard stock scope | — | — | — | — | — |
| `stock.postissuewaste.request` | Submit verified post-issue waste requests within stock and job scope | — | — | — | — | — |
| `controls.director.decide` | Exercise an explicit Director appointment with the required decision and resource scope | — | — | — | — | — |
| `stock.correction.request` | Propose compensating correction of a posted record | Y | Y | — | — | — |
| `stock.correction.approve` | Approve and post a valid compensating correction requested by another user | Y | — | — | — | — |
| `jobs.read` | View job records and material requirements/readiness | Y | Y | Y | — | — |
| `jobs.create` | Create draft job | Y | Y | — | — | — |
| `jobs.update` | Update permitted job details and material requirements | Y | Y | — | — | — |
| `jobs.activate` | Activate authorized draft job | Y | Y | — | — | — |
| `jobs.reserve` | Allocate available stock to active job | Y | Y | — | — | — |
| `jobs.release` | Release remaining job reservation | Y | Y | — | — | — |
| `jobs.close` | Complete or cancel a job and release outstanding reservations | Y | Y | — | — | — |
| `jobs.exception.request` | Submit a documented and revision-bound job exception request | — | Y | — | — | — |
| `jobs.exception.approve` | Authorize documented requirement/closure exceptions | Y | — | — | — | — |

Posting a reusable return also requires standard stock visibility through `materials.read`, `stock.balance.read` and `stock.movements.read`. A job-linked source requires `jobs.read` for posting, history, replay and recovery. [Reusable returns ADR](../adr/023-reusable-returns-and-issue-dispositions.md)

IMS-023 uses `jobs.read` for readiness and historical closure evidence and adds `jobs.close` for completion, cancellation, replay and recovery. The closure grant covers Q05-D6 automatic release. Standard stock scope controls free-stock quantities and revisions. The existing Management Approver and Factory Manager bundles support closure in engineering. Factory Manager operational ownership and final staff provisioning follow the company decisions. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

### 4.4 Reconciliation, migration and reporting

| Permission key | Authorized action | M | F | S | O | A |
|---|---|:---:|:---:|:---:|:---:|:---:|
| `counts.read` | View counts and discrepancy records | Y | Y | Y | — | — |
| `counts.record` | Record a physical observation | Y | Y | — | — | — |
| `adjustments.read` | View requests, approval status and posted references | Y | Y | Y | — | — |
| `adjustments.request` | Submit adjustment with reason and current evidence | Y | Y | — | — | — |
| `adjustments.approve` | Approve/reject another user's adjustment request | Y | — | — | — | — |
| `opening.prepare` | Prepare validated opening baseline/manual entry | Y | Y | — | — | — |
| `opening.approve` | Approve and commit signed-off opening baseline | Y | — | — | — | — |
| `reports.read` | View dashboard and standard inventory reports | Y | Y | Y | — | — |
| `reports.export` | Export authorized report scope, if SRS FR-RPT-04 implemented | Y | Y | — | — | — |
| `audit.business.read` | Review business audit events and relevant metadata | Y | — | — | — | — |

Manual opening requires signed count evidence and independent Director approval. Optional import prepares drafts under the same corresponding permissions. Routine receipts and issues use a named authorized operator. Returns also require their approved scope and source checks.

## 5. Conditional authorization and separation of duties

The three stock-control permissions with no base-role grants require recorded account appointments. A requester uses the family capability with standard stock scope. Waste also requires `jobs.read`. An appointed Director uses `controls.director.decide` with `stock.waste.post` and the same resource scope, and must be distinct from the stored requester. Queue, decision, replay and recovery all use current grants. Named company appointments belong to reviewed provisioning. [Stock-control authorization](../adr/029-controlled-write-off-and-post-issue-waste.md)

### 5.1 Adjustments and corrections

An approver must possess the corresponding approval permission, be active, and be a different account/user from the requester. This applies even when one person holds both business roles; each person must have exactly one named production identity. Approval of an adjustment is not a general authorization to edit ledger rows.

```mermaid
flowchart TD
    A[Authorized count observation] --> B[Prepare discrepancy request]
    B --> C{Independent authorized reviewer?}
    C -->|No| D[Deny approval; no stock change]
    C -->|Yes| E{Evidence current and stock rules valid?}
    E -->|No| F[Require reconciliation or reject]
    E -->|Yes| G{Approve?}
    G -->|No| H[Record rejection; no stock change]
    G -->|Yes| I[Atomically post adjustment and audit decision]
```

Only pending requests can be approved or rejected. An approval must re-check request status, committed stock version, reservation conflicts and domain invariants inside the same transaction as the posting. Repeated approval calls must not create duplicate movements. If stale, return a reconciliation-required result; never approve against outdated evidence. Record the decision actor, timestamp, reason and posted movement reference. Posted and rejected records remain immutable. The same control model applies to proposed correction requests; detailed compensation types remain subject to BR-08 and the domain design. These correction approval permissions elaborate a proposed workflow rather than silently changing approved company practice.

IMS-028 proposes separate submitter, independent reviewer and historical access scopes for write-off, waste, corrections and job exceptions. Current catalogue keys are only part of an eventual decision. Company appointment, exact resource scope and the reviewed variant must also apply. The proposed role mapping awaits Q-03 and Q-06 review. [Capability and disclosure matrix](../architecture/exception-correction-proposal.md#authorization-independence-and-disclosure)

### 5.2 Job states and exceptional actions

Factory Manager signs off the BOM digitally (optional external `signOffReference`, `Q04-D3`) and may approve a BOM they prepared themselves (`Q04-D2`). Independent checks remain mandatory for opening stock, count adjustments, write-offs and corrections. Public activation (`POST /api/v1/jobs/{id}/activate`) commits BOM approval, automatic maximum initial allocation and `draft -> active` atomically (`Q05-D1`–`D5`). Authorized operators issue within approved quantities, lifecycle and capacity (`POST /api/v1/stock/issues`). Ordinary job completion is digitally authorized by the Factory Manager after supervisor confirmation (`Q04-D4`). Completion and cancellation automatically release outstanding reservations (`Q05-D6`, implemented in IMS-023).

The [typed job decisions](../architecture/api-design.md#implemented-job-decisions) require `jobs.read` plus `jobs.exception.request` to propose, with the applicable stock or Factory Manager scope. Reduction also requires `jobs.activate` and exceptional closure requires `jobs.close`. Decisions require `jobs.read`, `jobs.exception.approve`, explicit `controls.director.decide` appointment, applicable response scope and a different actor from the persisted requester. Check `jobs.release` for a reduction with a release plan. The decision applies only to the reviewed job, evidence, quantity and revision. No approval waives stock invariants or immutable history.

### 5.3 Master data and visibility

Preserve historical material, unit, supplier, job and user references on archive. Gate 1 Operational Viewer gets an allowlisted active material and stock projection. Gate 1 Staff Viewer has standard movement and balance reads and supplier summaries. Company Supervisors need restricted job allocations plus approved stock availability. Future Storekeeper workflows need minimal posting and recovery data.

At Gate 1, `suppliers.read` grants supplier summaries. Read plus `suppliers.update` grants contact person, phone, email and notes. Linked receipts currently require supplier read. Create a separately scoped active supplier selector and posting evidence for Storekeeper. Broader grants expand discoverability or contacts. Recheck the scope for queries, history, mutation responses, replay and recovery. [Supplier catalogue ADR](../adr/017-supplier-catalogue-scope.md)

### 5.4 Account administration and privilege changes

- Require explicit company authorization for granting operational or approval roles. Record the authorization reference, granting administrator and before/after role set. This business authorization is distinct from the technical administrator's execution of the change.
- Prevent self-assignment or self-removal of privileged roles in routine administration. No administrator may deactivate their own account or remove the last active System Administrator role. Use controlled recovery for genuine lockout scenarios.
- Treat the System Administrator as a privileged security role; protect its credentials and audit its actions. An account administrator must not be permitted to bypass business approval checks, impersonate users or modify transaction history. A production administrator who also needs operational privileges must be independently authorized for those roles.
- Do not create an unrestricted application superuser role. Database/hosting access belongs to a separate operational security boundary; application RBAC does not prevent a privileged database operator from making direct changes. Restrict such access and document maintenance/recovery.
- Changes to account status and grants must take effect for subsequent protected requests, including already-issued sessions. Revoke or invalidate affected sessions/refresh credentials, or check the current user status and authorization version on every protected request. Do not rely solely on a long-lived stale role claim.
- Passwords must not be retrievable or logged. Reset via an approved one-time recovery mechanism or controlled temporary credential with mandatory change. Record reset events without recording the credential or token.

## 6. Backend and frontend enforcement contract

The API must authenticate the caller, load current effective permissions, apply resource/data-scope checks, validate state and business invariants, and commit the authorized operation with audit evidence. Never accept a role, approval identity, ownership or authorization result asserted by the browser. Authorization decisions should be made consistently through named policies; the final identity technology and middleware belong to the architecture design.

```text
Protected request
  -> authenticated, active account?
  -> required permission granted?
  -> permitted resource and response scope?
  -> state, separation-of-duties and stock constraints valid?
  -> atomic operation + audit record
  -> committed response
```

For REST APIs, use 401 for missing/invalid authentication, 403 for authenticated requests lacking permission, and a documented 409/422 response for state/business conflicts. A resource outside the user's visibility may return 404 to avoid disclosing its existence. Do not leak sensitive fields through error responses, list totals, search, exports, or direct object lookup. Authorization must cover bulk actions and every item in a multi-line posting; reject the full operation if any required permission or constraint is missing. Check permission changes before starting new protected operations; define concurrency semantics for in-flight requests in architecture and integration tests.

The UI should display navigation and buttons according to the authenticated user's capabilities. Hide inaccessible pages/actions; disable unavailable but permitted actions when a business state prevents them, with an explanatory message. A restricted user navigating directly to a URL should receive a clear access-denied view. UI checks improve usability but are not security controls.

## 7. Audit requirements

| Event group | Mandatory record |
|---|---|
| Authentication and recovery | Account identity (where known), event category, outcome, server time; no secrets or raw credentials. |
| Account/role changes | Actor, target account, action, prior/new status or role set, authorization reference and timestamp. |
| Inventory posting | Actor, operation ID, movement type, material/job/source reference, quantity and effective/recorded time. |
| Count and approval | Counter/requester, approver or rejecting reviewer, decision, reason, evidence reference, status and movement link. |
| Job and catalogue changes | Actor, entity ID, action, changed business fields, timestamp and reason where required. |
| Authorization denials | Appropriate sanitized action/resource category and outcome for investigation; avoid unnecessary personal data and excessive duplicate logging. |

Audit is immutable. Keep security events in designated admin scope and propose Management-only business audit pending the Q-03/Q-09 contradiction. Company retention and access apply by record class. Operational DTOs may expose only authorized actor and evidence context. Audit query endpoints remain planned.

## 8. Authorization acceptance tests

These are proposed test scenarios using synthetic users and data. Add integration tests exercising direct API calls and database effects, not only navigation visibility. Cross-reference existing requirement and acceptance IDs rather than renumber them.

| ID | Scenario | Expected result | Traceability |
|---|---|---|---|
| RBAC-T01 | Unauthenticated request to balance or posting endpoint | Denied; no business data or mutation | FR-AUTH-01/02, NFR-01 |
| RBAC-T02 | Staff Viewer attempts receipt, issue, job update, count or adjustment approval via direct API | Denied; no mutations | AT-06, BR-T16 |
| RBAC-T03 | Factory Manager posts valid receipt, allocation and issue | Permitted; domain and audit rules enforced | FR-STK-01/02, FR-JOB-03/04 |
| RBAC-T04 | Factory Manager submits count adjustment and attempts approval | Approval denied; balances unchanged | AT-05/06 |
| RBAC-T05 | Management Approver requests and attempts approval of own adjustment, including combined roles | Self-approval denied | AT-06, BR-T16 |
| RBAC-T06 | Distinct Management Approver approves valid pending adjustment | Exactly one adjustment posted; decision and actor recorded | AT-05, BR-10 |
| RBAC-T07 | Authorized approver uses stale count or violates reserved stock constraints | Domain conflict; no posting | BR-T10/11 |
| RBAC-T08 | Two approval calls race or repeat the same request | At most one committed posting | AT-03, BR-15 |
| RBAC-T09 | Operational Viewer requests supplier details, movement history, jobs, report export or audit | Denied; stock lookup remains available | FR-AUTH-02, NFR-06 |
| RBAC-T10 | System Administrator tries to post stock or read business reports without business role | Denied | FR-AUTH-02 |
| RBAC-T11 | Administrator attempts to grant own business approval role or deactivate self/last active admin | Denied; independent authorized provisioning/recovery required | FR-AUTH-03, NFR-01 |
| RBAC-T12 | Active user is deactivated or loses posting permission while a session exists | Subsequent protected requests respect updated status/grants | FR-AUTH-03 |
| RBAC-T13 | User tries to change or delete posted movement or audit record, including management | Denied; use compensating workflow | FR-STK-07, FR-AUD-02 |
| RBAC-T14 | Authorized manager attempts issue to completed/cancelled job | Domain conflict; no stock movement | FR-JOB-06, BR-14 |
| RBAC-T15 | Authorized user returns reusable material against valid historical issue | Allowed without reopening job; original issue and audit link retained | FR-STK-05, BR-05/14 |
| RBAC-T16 | Staff Viewer invokes account administration or password reset for another account | Denied | FR-AUTH-03/04 |
| RBAC-T17 | Approved account administrator resets a password | Reset audited; credential not exposed; prior affected sessions invalidated | FR-AUTH-04, NFR-01 |
| RBAC-T18 | Opening stock preparer attempts to approve own baseline | Denied, including combined roles | FR-IMP-01, BR-09 |
| RBAC-T19 | Role is revoked after user opens a permitted UI page; old UI submits a transaction | Backend denies subsequent submission | FR-AUTH-02/03 |
| RBAC-T20 | User attempts to invoke an unregistered action or inject a role/actor into payload | No implicit grant; identity derived from authenticated context | BR-15 |
| RBAC-T21 | User attempts multi-line posting including an unauthorized action | Entire posting rejected; no partial stock or audit success | FR-STK-08, BR-15 |
| RBAC-T22 | Business approver views business audit; account administrator views security audit | Each sees only granted scope; neither can modify events | FR-AUD-01/02 |
| RBAC-T23 | Company Supervisor requests assigned and unrelated job allocations and calls supplier, history and report endpoints | Only approved stock and authorized job fields returned. Out-of-scope rows and fields remain undisclosed | Q-03c/e, AT-06 |
| RBAC-T24 | Storekeeper posts linked receipt and recovers it after a session change | Active supplier selector and authorized result work. Contacts, unrelated history and revoked access stay denied | Q-03b/e, Q-08, AT-06 |
| RBAC-T25 | Write-off or bound exception submitted without applicable independent authority | Denied or pending without stock changes | Q-06, AT-04/06 |

Test every permission key for at least one granted and one denied role, plus relevant account/resource states. Validate the matrix against frontend capability mapping and API policy declarations. Include permission revocation and data-scope tests in the release gate. These tests are a plan, not completed verification.

## 9. Outstanding decisions and handover

| Decision | Disposition |
|---|---|
| RP-D01 (Q-03) | Storekeeper routine posting confirmed. Approve exact return, maintenance, opening, contact and report delegation. |
| RP-D02 (Q-03/Q-06) | Independent opening and count approval confirmed. Review approval thresholds, replacements/overruns and independence for exceptional actions. |
| RP-D03 (Q-03/Q-11) | Named Managing Director or designated IT administrator confirmed. Agree role grant and controlled recovery evidence. |
| RP-D04 (Q-03/Q-09) | Company Supervisor scope is restricted. Agree fields and job access. Q-03 allows Factory Manager full audit and Q-09 reserves audit to Management. Proposed interim business audit is Management-only and separate from security audit. |
| RP-D05 (Q-03/Q-07) | Factory Manager/authorized Storekeeper prepares signed-count manual opening. Independent Director approves. Confirm actual approver roster, evidence and mobile UAT. |
| RP-D06 (Q-11) | Company-owned hosting and named accounts confirmed. Agree support ownership, access review, retention and infrastructure access. |

Verify each role with authorized synthetic UAT and record named provisioning in company storage. Verify scoped recovery, independent approvals, live grant changes and safe workstation switching. Remove test users and approve the deployment matrix before live operation.

## 10. Implementation notes and handoff

- IMS-008 seeds the 41 keys and five Gate 1 bundles above. The catalogue contract test checks the exact keys, descriptions and grants. Update seeds, scopes, client checks, contracts and docs together with the approved role implementation.
- Use the shared permission policies, application authorization and transaction revalidation in later command and query handlers. Use `IndependentApproval` with the persisted requester or preparer. Use the database coordinator for account privilege changes.
- Gate 1 Operational Viewer gets active code, name, unit and availability. The company Supervisor job projection depends on RP-D04 and API-D04 field review.
- IMS-009 owns typed client integration. IMS-010 uses the current session to display scoped navigation. Server-side authorization remains authoritative.
- IMS-008 tests the guard behavior in RBAC-T05/06/09/10/11/18/19/20 using synthetic requests. Actual stock posting, stale count conflicts and repeated approval integrity under RBAC-T06/07/08 belong to the feature workflows.

See the [authorization ADR](../adr/011-authorization-foundation.md), [backend guide](../../backend/README.md#protect-application-operations) and [company validation](company-validation.md) for the Gate 1 catalogue and release target.

## Revision history

| Version | Date | Description |
|---|---|---|
| 0.1.0 | 2026-11-30 | Initial role definitions, permission catalogue, authorization conditions, acceptance scenarios and outstanding decisions. |
| 0.2.0 | 2026-12-06 | Reconciled company responsibilities and target scopes alongside the tested Gate 1 matrix. |
