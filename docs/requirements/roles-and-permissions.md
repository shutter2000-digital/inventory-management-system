# IMS — Roles and Permissions

**Version:** 0.1.0  
**Date:** 2026-11-30  
**Status:** Proposed MVP authorization baseline; company validation pending  
**Canonical path:** `docs/requirements/roles-and-permissions.md`  
**Related documents:** [SRS.md](SRS.md), [business-rules.md](business-rules.md)

## 1. Purpose and authority

This document elaborates the SRS section 3 and FR-AUTH-01–04, FR-AUD-01–02, FR-REC-01–04, FR-ADM-01 and BR-15. It defines application authorization, not an unverified company hierarchy. The SRS remains the requirements baseline; the business-rules document governs stock and job invariants. Changes affecting these documents must be coordinated in the same pull request.

The initial company interview explicitly identified management/directors and the factory manager as staff who should be able to enter or edit stock information, with other employees able to view stock. Assistant managers and supervisors contribute to existing record updates, but their digital posting privileges were not explicitly approved. The precise adjustment approval, account administration, audit access and export responsibilities remain unresolved (SRS Q-03). All detailed permission assignments in this document are proposed engineering defaults, subject to company validation before live use. 'Edit stock' means authorized transaction posting, not arbitrary modification of balances or historical ledger entries.

## 2. Authorization model

Use server-enforced role-based access control (RBAC) with action-specific permissions. A user has one named account and one or more approved role assignments. A role is a bundle of permissions; permissions are checked at the application service/API boundary. Use stable permission identifiers from section 4 in authorization policies, tests and issue descriptions. The MVP uses predefined role bundles, not a custom role editor or per-user permission overrides.

A role name never overrides a business invariant. Effective permissions are the union of the user's active role grants, subject to account status, resource state, independent approval requirements and applicable data restrictions. Deny by default. Unauthenticated or disabled users have no business permissions. Even a user with both Factory Manager and Management Approver roles cannot approve their own adjustment request. System administrators do not automatically inherit business access.

## 3. Proposed roles

| Code | Role | Intended users | Responsibility and scope |
|---|---|---|---|
| `MANAGEMENT_APPROVER` | Management Approver | Authorized directors/management | Business oversight, inventory operation, approval of adjustments and exceptional corrections, business audit review. |
| `FACTORY_MANAGER` | Factory Manager | Authorized factory manager | Manage catalogue, suppliers and jobs; post routine stock events; reserve/release materials, count stock and request adjustments. |
| `STAFF_VIEWER` | Staff Viewer | Assistant manager and supervisor by default | Read catalogue, suppliers, inventory, movement history, jobs, reconciliation status and standard business reports. No mutations until expressly approved. |
| `OPERATIONAL_VIEWER` | Operational Viewer | Manufacturing staff and installation technicians, where accounts are needed | View active material names/codes, units and stock availability; no supplier contacts, full job records, audit logs or exports. |
| `SYSTEM_ADMIN` | System Administrator | Company-designated technical/account administrator | Create, activate, deactivate, recover and assign accounts; administer account metadata; review identity/security audit events. No stock or business report access by virtue of this role alone. |

Operational users without an account may perform physical work recorded by an authorized operator. Never share an account or attribute a digital posting to a technician who did not submit it. A separately recorded physical performer, where necessary and approved, does not replace the authenticated posting actor.

The Management Approver and Factory Manager are operational application roles, not software developer roles. Student developers should use isolated development accounts and synthetic data. After handover, the company owns production user provisioning and operational approvals.

## 4. Permission catalogue and role matrix

**Legend:** Y = granted; — = not granted. M = Management Approver; F = Factory Manager; S = Staff Viewer; O = Operational Viewer; A = System Administrator. Conditions in section 5 apply even where access is granted. The matrix is the authoritative proposed role-to-permission mapping; the SRS table is its summary. Do not grant additional capabilities implicitly through UI visibility or role naming.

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
| `stock.correction.request` | Propose compensating correction of a posted record | Y | Y | — | — | — |
| `stock.correction.approve` | Approve and post a valid compensating correction requested by another user | Y | — | — | — | — |
| `jobs.read` | View job records and material requirements/readiness | Y | Y | Y | — | — |
| `jobs.create` | Create draft job | Y | Y | — | — | — |
| `jobs.update` | Update permitted job details and material requirements | Y | Y | — | — | — |
| `jobs.activate` | Activate authorized draft job | Y | Y | — | — | — |
| `jobs.reserve` | Allocate available stock to active job | Y | Y | — | — | — |
| `jobs.release` | Release remaining job reservation | Y | Y | — | — | — |
| `jobs.close` | Complete or cancel a job and release outstanding reservations | Y | Y | — | — | — |
| `jobs.exception.approve` | Authorize documented requirement/closure exceptions | Y | — | — | — | — |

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

Bulk import preview/validation (FR-IMP-02) is optional; use the corresponding catalogue/opening preparation permissions if implemented. Approve opening stock only after company sign-off. Independent preparer and approver is proposed for opening baselines as an additional E4 safeguard, to be confirmed under Q-03/Q-07. It is not an established company procedure. Routine stock receipt/issue/return remains single-operator posting, rather than requiring approval of every event.

## 5. Conditional authorization and separation of duties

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

### 5.2 Job states and exceptional actions

The Factory Manager and Management Approver may activate, allocate, issue and close jobs only when the lifecycle and inventory rules permit. Closure/cancellation releases outstanding reservations atomically; prior issues remain recorded. Authorized returns/corrections to historical jobs remain possible without reopening them. No role may create new issues/reservations for closed jobs. A requirement/closure exception requires an explicit recorded Management Approver decision, not a flag supplied by a caller. The exact independent approval requirement for job exceptions should be agreed before live use; until then, require a distinct authorized approver for any exception requested by staff. No exception may waive physical stock invariants, return limits or audit requirements.

### 5.3 Master data and visibility

Archiving is not deletion. Preserve historic material, supplier, job and user references. Neither business role may reinterpret historic units or override precision rules. Operational Viewers receive only the approved stock lookup fields; hide internal identifiers where unnecessary, supplier contacts, job/customer detail, movement actor details, audit events and export actions. Use restricted API response models, not client-side concealment. Staff Viewers receive standard business read access, not unrestricted security/audit data. Confirm both viewer scopes with management.

For IMS-012, `suppliers.read` grants the supplier summary, including permitted archived records. Effective `suppliers.read` and `suppliers.update` together allow contact name, phone, email and notes in the server projection. Staff Viewer receives the summary while RP-D04 awaits company confirmation. Mutations, replay and recovery also verify current detail scope. [Supplier catalogue ADR](../adr/017-supplier-catalogue-scope.md)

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

All application audit records are read-only; there is no `audit.update` or `audit.delete` permission. Retention and controlled archival are hosting/management policy decisions, not ordinary application operations. Business and security audit views expose only their relevant scope; ordinary business users may still see transaction actors and approval status in authorized operational records. Protect exports, backups and logs with appropriate access controls. Retain historical actor references even after account deactivation.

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
| RBAC-T18 | Opening stock preparer attempts to approve own baseline | Denied under proposed independent approval policy | FR-IMP-01, BR-09 |
| RBAC-T19 | Role is revoked after user opens a permitted UI page; old UI submits a transaction | Backend denies subsequent submission | FR-AUTH-02/03 |
| RBAC-T20 | User attempts to invoke an unregistered action or inject a role/actor into payload | No implicit grant; identity derived from authenticated context | BR-15 |
| RBAC-T21 | User attempts multi-line posting including an unauthorized action | Entire posting rejected; no partial stock or audit success | FR-STK-08, BR-15 |
| RBAC-T22 | Business approver views business audit; account administrator views security audit | Each sees only granted scope; neither can modify events | FR-AUD-01/02 |

Test every permission key for at least one granted and one denied role, plus relevant account/resource states. Validate the matrix against frontend capability mapping and API policy declarations. Include permission revocation and data-scope tests in the release gate. These tests are a plan, not completed verification.

## 9. Outstanding decisions and handover

| Decision | Proposed default | Validation required |
|---|---|---|
| RP-D01 (Q-03) | Management and factory manager post routine transactions; assistant manager/supervisor view only | Confirm named staff who actually enter stock and maintain catalogue. |
| RP-D02 (Q-03) | Distinct management approver for adjustment, correction and proposed job exceptions | Confirm sufficient distinct authorized people, approval timing and fallback if none is available. Do not implement automatic self-approval; revise the SRS and business rules if a different controlled model is agreed. |
| RP-D03 (Q-03/Q-11) | Company-designated account administrator, separate from default business grants | Confirm account ownership, role-grant authorization, reset and recovery authority. |
| RP-D04 (Q-03/Q-09) | Staff Viewer sees standard reports, Operational Viewer stock lookup only | Confirm supplier/job visibility, audit access and export policy. |
| RP-D05 (Q-03/Q-07) | Opening baseline prepared and independently approved after sign-off | Confirm migration preparer, approver and evidence required. |
| RP-D06 (Q-11) | Named accounts; company owns hosting, recovery and access review | Confirm support owner, access review cadence, audit retention and privileged infrastructure access. |

Before production, create an approved user-to-role register (outside the public repository), verify each role using synthetic UAT accounts, confirm recovery and at least one independent approval path, and remove temporary developer/test accounts. Provide a handover guide for onboarding, deactivation, role changes and escalation. Any change from the provisional matrix must be reviewed in the SRS and business rules, with related tests updated. Production use remains blocked until the company approves the permission matrix and account ownership.

## 10. Implementation notes and handoff

- IMS-008 seeds the 41 keys and five role bundles above. The backend checks the catalogue against this section and verifies PostgreSQL seeds. Account state and effective grants come from the current server-side session.
- Use the shared permission policies, application authorization and transaction revalidation in later command and query handlers. Use `IndependentApproval` with the persisted requester or preparer. Use the database coordinator for account privilege changes.
- The Operational Viewer lookup scope permits only active material lookup. Use an allowlisted projection for code, name, unit and availability. Wider projections and their fields remain subject to RP-D04 and API-D04.
- IMS-009 owns typed client integration. IMS-010 uses the current session to display scoped navigation. Server-side authorization remains authoritative.
- IMS-008 tests the guard behavior in RBAC-T05/06/09/10/11/18/19/20 using synthetic requests. Actual stock posting, stale count conflicts and repeated approval integrity under RBAC-T06/07/08 belong to the feature workflows.

The permissions in this document remain proposed until company validation. See the [authorization ADR](../adr/011-authorization-foundation.md) and [backend integration guide](../../backend/README.md#protect-application-operations).

## Revision history

| Version | Date | Description |
|---|---|---|
| 0.1.0 | 2026-11-30 | Initial role definitions, permission catalogue, authorization conditions, acceptance scenarios and outstanding decisions. |
