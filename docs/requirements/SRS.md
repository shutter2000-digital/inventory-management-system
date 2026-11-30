# Software Requirements Specification — Inventory Management System

**Organization:** Shutter 2000 Plus (Pvt) Ltd  
**Project:** NexaDigital — IS3200 Go-Digital Project  
**Version:** 0.1.0  
**Date:** 2026-11-30  
**Status:** Proposed MVP requirements — pending stakeholder validation  
**Repository:** `inventory-management-system`  
**Canonical path:** `docs/requirements/SRS.md`

## 1. Purpose and background

Shutter 2000 Plus manufactures, installs and repairs customized roller doors. Inventory includes slats, motors, remotes, circuit boards, paint and other materials. The initial company interview established that stock information is distributed across written records, physical counts and Excel waste records. Material usage against jobs is manually recorded. A reported motor shortage postponed an installation after stock was believed to be available. Management requested consolidated visibility of stock inflows, outflows and balances. The interview described stock mismatches as rare and shortages as occasional; this specification does not assume widespread inventory loss.

The IMS shall provide a dependable digital representation of physical inventory, improve material readiness decisions, support accountability and simplify reporting. It shall complement rather than replace physical stock verification. The system is an internal staff-facing application, not an online storefront, accounting platform or full manufacturing ERP.

### 1.1 Objectives

- Establish a consistent material catalogue and auditable stock movement history.
- Provide current on-hand, reserved and available quantities.
- Enable job-linked allocation, issue, return and reconciliation.
- Identify shortages and low-stock conditions before they disrupt fulfillment.
- Improve stock reporting and audit preparation.
- Deliver a usable desktop web application with training and sustainable handover.

### 1.2 Source and status conventions

| Code | Meaning |
|---|---|
| E1 | Initial company interview (primary evidence summarized in the Analysis Report). |
| E2 | IS3200 Analysis Report, especially sections 5, 6 and 10. |
| E3 | IS3200 Strategic Report, especially sections 4, 8 and 10. |
| E4 | Proposed engineering control or implementation decision; not a confirmed existing company procedure. |

**Priority:** M = Must have for MVP; S = Should have if capacity permits; C = Could have after MVP; X = Out of scope. Evidence codes identify the origin of the requirement, not approval of every implementation detail. All E4 rules and provisional permissions require review before production use. Requirements marked M are proposed MVP commitments; they are not automatically company-approved.

## 2. Scope

| Area | MVP | Deferred or excluded |
|---|---|---|
| Access | Named staff accounts, authorization, account administration | Customer accounts, public stock access, SSO unless requested |
| Inventory | Catalogue, stock receipts, issues, returns, waste, adjustments, reconciliation | Barcode hardware, multi-warehouse transfers, batch/serial tracking unless validated |
| Jobs | Job reference, requirements, reservations, issues, closure | Full order management, invoicing, automatic bill of materials |
| Supply | Supplier records, delivery references and low-stock review | Automated purchasing, supplier portals, payment processing |
| Reporting | Dashboard, balances, movements, job usage, low-stock and count differences | Full costing, accounting integration, advanced analytics |
| Data migration | Validated opening balances and manual entry; CSV import/export preferred | Unverified historical reconstruction, unattended imports |
| Delivery | Desktop-first web application, secure deployment, backups and user guide | Native mobile application, offline synchronization, public website/CRM integration |

No special equipment or new customer-facing application is required. A single stock location is the provisional MVP scope; confirm whether stockrooms or bins need independent balances. The website and CRM toolkit are separate workstreams.

## 3. Stakeholders and permissions

The company identified directors/management, factory manager, assistant manager, supervisor, manufacturing staff and installation technicians. Management and factory manager editing were discussed; other personnel's permissions must be confirmed. System roles are permission bundles rather than an assertion of the organizational hierarchy.

| Role (proposed) | View inventory/reports | Catalogue/suppliers | Jobs/reservations | Receipts/issues/returns | Request adjustment | Approve adjustment | Manage accounts |
|---|---|---|---|---|---|---|---|
| Management approver | Yes | Yes | Yes | Yes | Yes | Yes* | No |
| Factory manager | Yes | Yes | Yes | Yes | Yes | No* | No |
| Assistant manager / supervisor | Yes | No | No | No | No | No | No |
| Operational viewer | Limited | No | No | No | No | No | No |
| System administrator | Account/admin metadata only | No | No | No | No | No | Yes |

*Proposed separation of duties: an adjustment requester must not approve their own request. Confirm whether sufficient authorized people exist; agree a controlled alternative if not. A person may hold multiple approved roles, but the no-self-approval rule still applies. Grant assistant manager/supervisor transaction permissions only after confirmation. Manufacturing and technician access is optional based on need; their staff actions may be recorded by authorized users. No default public registration.

## 4. Functional requirements

Each requirement has a stable ID, priority, evidence basis and acceptance criterion. Implementations should use these IDs in issue descriptions, test names and pull requests. All enforcement must occur on the server, not just in the frontend.

### 4.1 Identity and access

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-AUTH-01 | Allow active staff accounts to authenticate and sign out securely. | M / E1,E4 | Valid credentials establish an authenticated session; invalid or disabled accounts do not. Sign-out invalidates the applicable session. |
| FR-AUTH-02 | Restrict every operation and report by assigned permissions. | M / E1,E4 | A viewer cannot post a stock issue or call the corresponding API directly. |
| FR-AUTH-03 | Allow authorized administrators to create, activate, deactivate and assign roles to accounts. | M / E4 | Disabled users lose access; prior transaction authors remain identifiable. |
| FR-AUTH-04 | Provide a controlled password reset/recovery procedure. | M / E4 | Authorized recovery resets access without exposing existing passwords; action is audited. |

### 4.2 Materials and suppliers

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-MAT-01 | Create, search and maintain materials with unique internal code, name, category, base unit, active status and optional notes. | M / E1,E3,E4 | Two active materials cannot share a code; motor, slat and paint examples can be stored with suitable units. |
| FR-MAT-02 | Support integer or decimal quantities according to the material's approved unit precision. | M / E1,E4 | Fractional motors are rejected; valid fractional length/volume quantities are accepted. |
| FR-MAT-03 | Configure an optional low-stock threshold in the material's base unit. | M / E3,E4 | A material is flagged when available quantity is at or below its configured threshold. Unconfigured thresholds are clearly identified. |
| FR-MAT-04 | Archive materials without removing their historical movements. | M / E4 | A material with a nonzero balance, outstanding reservations or unresolved stock transaction cannot be archived; archived items are excluded from new routine transactions. |
| FR-SUP-01 | Maintain supplier names, internal references, optional contact details and active status. | M / E1,E3 | Authorized users can create and find suppliers and associate a receipt with one. Historical references survive archiving. |

### 4.3 Receipts, stock issues and movement ledger

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-STK-01 | Post verified stock receipts with material, quantity, effective date, supplier (where applicable), delivery reference and actor. | M / E1,E3 | Receiving 10 units from zero creates one auditable movement and raises on-hand to 10. |
| FR-STK-02 | Post stock issues linked to a job or approved non-job purpose, with quantity and actor. | M / E1,E3 | Issuing 3 unreserved units from 10 available leaves 7 on hand; invalid quantities or insufficient availability are rejected. |
| FR-STK-03 | Display current on-hand, reserved and available quantities by material. | M / E1,E3 | Balances reflect committed transactions and active reservations, including a refresh after posting. |
| FR-STK-04 | Provide searchable movement history filtered by date, material, type, job and supplier where applicable. | M / E1,E3 | A user can trace a receipt and issue to their references, timestamps and actors. |
| FR-STK-05 | Record reusable returns linked to an original issue and job/purpose. | M / E3,E4 | Returning one previously issued usable unit raises on-hand once; excess cumulative return is rejected. |
| FR-STK-06 | Record damage and waste with quantity, reason and source context. | M / E1,E3,E4 | Disposal of a damaged unit still in usable stock reduces on-hand; waste already issued to a job does not reduce stock a second time. |
| FR-STK-07 | Prevent direct editing or deletion of posted movements; use controlled correction transactions. | M / E4 | Original records remain visible and reversals reference the original movement and reason. |
| FR-STK-08 | Make posting atomic and resistant to duplicate submissions and concurrent overselling. | M / E4 | Repeating the same submission creates one movement; concurrent issues cannot consume more available stock than exists. |

### 4.4 Jobs and reservations

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-JOB-01 | Maintain a unique job card reference, optional description, planned date and lifecycle status. | M / E1,E3 | Authorized staff create and find a job without duplicating its reference. No unnecessary customer personal data is required. |
| FR-JOB-02 | Record material requirements per job in approved base units. | M / E1,E3,E4 | A job can list several materials and required quantities; changing a requirement cannot reduce it below material already committed/issued without an explicit exception process. |
| FR-JOB-03 | Reserve and release available materials for active jobs without changing physical stock. | M / E3,E4 | Reserving 3 of 10 units yields on-hand 10, reserved 3 and available 7. Releasing restores availability. |
| FR-JOB-04 | Issue reserved material to its associated job and consume the reservation atomically. | M / E3,E4 | Issuing the 3 reserved units leaves on-hand 7, reserved 0 and available 7. |
| FR-JOB-05 | Show job material readiness and shortfall using requirements, net issue and reservations. | M / E3,E4 | A job requiring 5 units with 2 issued and 1 reserved shows 2 still unallocated; no automatic promise of delivery is made. |
| FR-JOB-06 | Close or cancel jobs with outstanding reservations explicitly released and usage reconciled. | M / E3,E4 | Closure or cancellation clears remaining reservations, preserves movement history and records the reason for cancellation or accepted discrepancy. |

Proposed job states: Draft → Active → Completed, or Cancelled. Only active jobs may reserve or receive new issues. Authorized returns and corrections to historical jobs remain possible, with audit evidence, without silently reopening the job. The IMS does not determine customer payment or quotation approval; authorized staff create a job after the existing business authorization step.

### 4.5 Stock counts and corrections

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-REC-01 | Record a physical count with material, observed quantity, expected quantity at count time, actor and timestamp. | M / E1,E3,E4 | Count of 8 against recorded 10 produces a discrepancy of -2 without immediately changing the ledger. |
| FR-REC-02 | Submit and approve stock adjustments with reason, quantity and related count/reference. | M / E3,E4 | Approval of a valid -2 adjustment posts one movement and changes on-hand from 10 to 8; rejection changes no stock. |
| FR-REC-03 | Detect stale count information and reservations affected by corrections. | M / E4 | If transactions occur after counting, require a fresh count or documented reconciliation before approving. If actual stock is below reserved quantity, resolve the allocation conflict through an authorized workflow before posting the adjustment. |
| FR-REC-04 | Keep adjustment request, approval and posting status visible. | M / E4 | Users can distinguish pending, rejected and posted adjustments, including requester and approver. |

### 4.6 Dashboard, reports and data exchange

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-RPT-01 | Show stock balances, low-stock items, recent movements and actionable shortages on a dashboard. | M / E1,E3 | A posted issue is reflected in the balance and relevant low-stock status on refresh. |
| FR-RPT-02 | Provide stock balance, movement, job material usage and discrepancy reports with date/material filters where applicable. | M / E1,E3 | Report totals reconcile with the ledger for the selected period. Current and as-of balances are clearly distinguished. |
| FR-RPT-03 | Show incoming receipts and consumption trends by material without summing unlike units. | S / E1,E3 | Quantities for pieces, lengths and volumes are not combined into a misleading total. |
| FR-RPT-04 | Export authorized report data to CSV or Excel-compatible format. | S / E1,E4 | Exported filters and quantities match the displayed report; formula injection is prevented. |
| FR-IMP-01 | Support validated opening-stock migration from approved spreadsheets or controlled manual entry. | M / E1,E3 | Opening quantities are recorded as attributable opening movements after sign-off, not overwritten balances. |
| FR-IMP-02 | Provide bulk catalogue/opening import preview and validation with row-level errors. | S / E1,E4 | Duplicate material codes and invalid units are flagged before commit; invalid data does not partially post stock. |

### 4.7 Audit and administration

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-AUD-01 | Record stock postings, adjustments, permission changes, account changes and significant catalogue changes. | M / E3,E4 | An authorized reviewer can identify actor, action, timestamp, entity and relevant before/after information. |
| FR-AUD-02 | Restrict audit history access and prevent ordinary users from changing records. | M / E4 | Unauthorized audit access and mutation attempts are rejected. Secrets and credentials never appear in audit data. |
| FR-ADM-01 | Manage approved categories and units or an agreed controlled catalogue of those values. | M / E4 | Used units cannot be deleted or have their meaning silently altered. |

## 5. Inventory business rules

These rules form the proposed domain contract and must be reviewed before database/API design is finalized.

| ID | Rule |
|---|---|
| BR-01 | On-hand = opening stock + receipts + usable returns + positive adjustments − issues − in-stock waste − negative adjustments. Reversals are signed compensating movements. |
| BR-02 | Reserved = sum of active unconsumed reservations. Available = on-hand − reserved. Neither reserve nor release changes physical stock. |
| BR-03 | Normal postings enforce on-hand ≥ 0, reserved ≥ 0 and available ≥ 0, atomically. A physical shortage below reservations triggers a conflict requiring authorized reservation release/reallocation and reconciliation, not silent alteration of the count. |
| BR-04 | An unreserved issue may consume only available stock. A reserved issue may consume that job's reservation; it cannot consume another job's reservation. For MVP, treat reserved and unreserved portions as explicit operations or lines in one atomic posting. |
| BR-05 | A usable return references the original issue. Cumulative returns plus recorded post-issue waste cannot exceed the original issue quantity. |
| BR-06 | Damage or waste before issue reduces usable on-hand; damage or waste after issue records disposition against the original issue without another stock deduction. If damaged goods must be physically retained, record them separately from usable stock; quarantine inventory is deferred unless confirmed necessary. |
| BR-07 | All quantities use the material's base unit and declared precision. Do not silently convert units; conversion rules, if approved, must be explicit. Store decimal quantities without binary floating-point rounding errors. |
| BR-08 | Posted movements are immutable to application users. Corrections require a linked compensating transaction, reason and approval where applicable; reject corrections that violate current stock constraints or unresolved dependent transactions. |
| BR-09 | Opening stock requires a verified baseline date and company sign-off; one approved opening per material per migration, with duplicate import protection. Later differences are adjustments. |
| BR-10 | Adjustments require an authorized reason, current count/reconciliation evidence and the agreed approval workflow. Approval and posting succeed or fail together. |
| BR-11 | Effective date and actual recorded timestamp are separate. Store audit timestamps consistently; display local Sri Lanka time. Default to current-date posting. Backdating is disabled until company rules and historical reporting semantics are agreed. |
| BR-12 | Master-data changes must not reinterpret historic quantities. Base unit/precision changes after movement history require controlled migration or a new material identity. |
| BR-13 | Low-stock alerts are advisory; no automatic purchase or schedule commitment is created. |
| BR-14 | Completed/cancelled jobs retain their history. Closure releases remaining reservations atomically and requires reconciliation or a recorded authorized exception. |
| BR-15 | Enforce authorization and stock invariants at the backend/database transaction boundary. Use an idempotency key or equivalent unique operation identifier to prevent repeated postings. |

### 5.1 Example ledger scenarios (synthetic data)

| Action | On-hand | Reserved | Available |
|---|---:|---:|---:|
| Opening receipt | 10 | 0 | 10 |
| Reserve 3 motors for Job A | 10 | 3 | 7 |
| Issue 3 reserved motors to Job A | 7 | 0 | 7 |
| Return 1 usable motor from Job A | 8 | 0 | 8 |
| Record 1 of Job A's remaining issued motors as waste | 8 | 0 | 8 |
| Dispose of 1 damaged motor from current usable stock | 7 | 0 | 7 |
| Approve count adjustment +2 | 9 | 0 | 9 |

The example assumes no other activity and valid original issue references. It illustrates quantity conservation, not company stock data. Net issued quantity includes post-issue waste; a usage report must distinguish usable returns, waste disposition and remaining net issue instead of treating them as separate deductions.

## 6. Conceptual data requirements

This is a logical entity list, not the final physical schema.

| Entity | Essential information / relationships |
|---|---|
| User, Role, Permission | Named account, status, roles, permission grants; historical actor references |
| Material, Category, Unit | Unique code, name, base unit, precision, threshold, active status |
| Supplier | Internal reference, name, authorized optional contacts, status |
| Job | Unique job card reference, status, planned date, notes |
| JobMaterialRequirement | Job, material, required quantity |
| Reservation | Job, material, allocated and consumed/released quantities, lifecycle history |
| StockTransaction / StockMovement | Posting ID, movement type, material, signed quantity, effective and recorded time, actor, optional supplier/job, source references and idempotency identifier |
| StockBalance | Derived/projection of committed stock ledger and reservations; not independently editable |
| StockCount | Counted and expected quantity, material, count time, actor, ledger version/reference |
| AdjustmentRequest | Count/reference, discrepancy, reason, request and approval status, approver and posted movement reference |
| AuditEvent | Actor, action, entity reference, timestamp, approved audit details |

The physical schema should enforce unique identifiers, relational integrity, decimal precision and transaction safety. The source of truth for usable stock is the posted ledger. Cached balances, if used, must be maintained transactionally and reconcilable. No cost valuation or accounting method is assumed.

## 7. Main use cases

```mermaid
flowchart TD
    A[Approved job card] --> B[Record material requirements]
    B --> C{Sufficient available stock?}
    C -->|Yes| D[Reserve material]
    C -->|No| E[Record shortage and review replenishment]
    E --> F[Receive and verify stock]
    F --> C
    D --> G[Issue against job]
    G --> H[Record returns or waste if applicable]
    H --> I[Reconcile job usage]
    I --> J[Close job and release remaining reservations]
```

| Use case | Actor | Normal outcome | Exception |
|---|---|---|---|
| UC-01 Receive stock | Authorized operator | Verified receipt posted | Invalid unit/quantity/reference rejected |
| UC-02 Allocate material | Factory manager | Reservation created against active job | Shortfall displayed; no over-reservation |
| UC-03 Issue material | Authorized operator | Issue and reservation update committed together | Insufficient available/reserved quantity rejected |
| UC-04 Return or record waste | Authorized operator | Disposition recorded against issue or current stock | Invalid source/excess quantity rejected |
| UC-05 Reconcile physical stock | Counter and approver | Count and approved adjustment recorded | Stale count or allocation conflict requires resolution |
| UC-06 Review stock status | Manager/viewer | Relevant balances and reports displayed | No permission → access denied |
| UC-07 Manage accounts | System administrator | Account/role changes audited | Unauthorized assignment rejected |

## 8. Non-functional requirements

Numeric targets below are proposed engineering acceptance targets, not measured company workload or service commitments. Confirm with stakeholders and revise through version control.

| ID | Requirement | Proposed verification |
|---|---|---|
| NFR-01 Security | Authentication, server-side authorization, secure password hashing or approved identity provider, TLS in production, secret management, secure sessions and input validation. | Test unauthorized API access, invalid input and session lifecycle; review configuration. |
| NFR-02 Integrity | Stock writes are atomic, concurrent-safe, idempotent and auditable. | Integration tests with real database, duplicate requests and concurrent issue attempts. |
| NFR-03 Performance | Routine balance/search and stock posting should complete within 2 seconds at p95 in a defined test environment with 10 concurrent users and a synthetic catalogue of 1,000 items / 50,000 movements. These are initial targets, not observed demand. | Repeatable load test, document environment and results. |
| NFR-04 Usability | Desktop-first, keyboard-operable forms, clear validation messages, explicit units and status labels; no reliance on color alone. | Staff walkthrough of receipt, issue, lookup and reporting; keyboard checks. |
| NFR-05 Recovery | Document automated daily backup, restore and ownership; proposed RPO 24h and RTO 4h, subject to hosting/company approval. | Restore a test backup and record recovery duration and integrity checks. |
| NFR-06 Privacy | Collect minimal staff/supplier/job data; no real customer data in demo or public repository. Restrict logs, exports and backups. | Review field inventory and access rules; use synthetic fixtures. |
| NFR-07 Maintainability | Modular application, reproducible setup, versioned migrations, automated tests, CI checks, ADRs and API documentation. | Clean clone builds and tests successfully using documented commands. |
| NFR-08 Compatibility | Support current desktop Chrome and Edge; validate actual company devices and display sizes. | Browser smoke tests and staff acceptance. |
| NFR-09 Reliability | Do not display successful stock posting until committed. Network loss must result in a clear failure/unknown status and safe retry. | Simulate request interruption and repeat with same operation identifier. |
| NFR-10 Observability | Record application errors and operational health without exposing secrets or unnecessary personal information. | Inspect health check and sanitized log output. |
| NFR-11 Localization | Display dates in Asia/Colombo; use unambiguous dates and quantity/unit labels. English interface is provisional; confirm Sinhala/Tamil needs. | Verify timestamp conversion and staff comprehension. |

## 9. External interfaces and technical constraints

- Desktop web UI: login, dashboard, materials, suppliers, stock movements, jobs, stock counts/adjustments, reports and account administration.
- Application API: authenticated operations with explicit validation and predictable error responses. Specific endpoints and request/response contracts belong in the API design.
- Database: persistent relational storage, migrations and transactional stock controls.
- Spreadsheet: agreed CSV/Excel-compatible template, validation and protected exports. Exact import format follows approved samples.
- No public website, CRM, payment or accounting integration is required in the MVP.
- Proposed stack: React + TypeScript (Vite), ASP.NET Core/.NET 10, EF Core, PostgreSQL, Docker and GitHub Actions; modular monolith. Confirm stack and hosting before recording architecture decisions. This is a design proposal, not a business requirement.

## 10. Acceptance and release criteria

| ID | Acceptance scenario | Traceability |
|---|---|---|
| AT-01 | Receive, reserve, issue and return synthetic stock; reconcile all three quantities after every event. | FR-STK-01–05, FR-JOB-03–04, BR-01–05 |
| AT-02 | Reject negative, zero, excessive and invalid-precision quantities; no ledger change on failure. | FR-MAT-02, FR-STK-02, BR-03, BR-07 |
| AT-03 | Two parallel issues exceeding available stock cannot both succeed; duplicate request posts only once. | FR-STK-08, BR-15, NFR-02 |
| AT-04 | Record in-stock and post-issue waste without double deduction; reject over-disposition. | FR-STK-06, BR-05–06 |
| AT-05 | Count, approve or reject adjustment; verify stale count handling and conflict with reservations. | FR-REC-01–04, BR-10 |
| AT-06 | Viewer cannot mutate records via UI or direct API; unauthorized approval and self-approval rejected. | FR-AUTH-02, FR-REC-02, NFR-01 |
| AT-07 | Close/cancel job and release remaining reservations; history remains visible. | FR-JOB-06, BR-14 |
| AT-08 | Dashboard/report quantities match ledger; archived items retain history. | FR-RPT-01–02, FR-MAT-04 |
| AT-09 | Invalid import rejected; approved opening balance recorded once; export safe if implemented. | FR-IMP-01–02, FR-RPT-04, BR-09 |
| AT-10 | Restore backup, reproduce build and demonstrate user documentation. | NFR-05, NFR-07 |

Release gates:

1. **Development/demo:** agreed MVP rules, synthetic data, successful automated and scenario tests; no production claims.
2. **Company UAT:** authorized staff execute agreed workflows, record defects and accept or request changes. Confirm roles, units, opening balances and operational procedures.
3. **Production handover:** company authorizes live use; reconcile opening stock, configure access and backup ownership, train staff, document recovery/support and obtain acceptance. If authorization or readiness is unavailable, deliver a clearly labeled tested prototype instead of claiming live deployment.

### 10.1 Business value measurement

Compare like-for-like stock lookup time, report preparation time, sample stock accuracy and recorded material-related delays before/after authorized adoption. Document sample sizes and observation periods. No improvement percentage or financial saving is assumed in advance.

## 11. Outstanding decisions and validation questions

| ID | Question / decision | Impact | Priority |
|---|---|---|---|
| Q-01 | What are actual item names, codes, categories and units? How are slats and paint measured? Are conversions needed? | Catalogue, quantity validation, import | Blocking for production |
| Q-02 | Is a single stock location adequate? Are finished goods, spare parts, damaged items or remnants tracked separately? | Stock model and scope | Blocking for schema scope |
| Q-03 | Who can view, post, approve adjustments and manage users? Can two distinct people approve/request? | RBAC, audit, acceptance | Blocking for production |
| Q-04 | What job card fields and references exist? Are jobs created after advance payment, and how are requirements estimated? | Job model and linkage | High |
| Q-05 | Is formal reservation acceptable? How should shortages, cancellations and partial issues be handled? | Allocation rules | High |
| Q-06 | How are usable returns, cut remnants and damaged/wasted quantities currently handled? What counts as usable stock? | Movement types and reconciliation | High |
| Q-07 | What source spreadsheet/book format, opening count process and approval date should be used? | Migration and opening ledger | Blocking for live use |
| Q-08 | Who receives deliveries; which supplier/delivery references are available? Is purchase ordering needed? | Receipt design, deferred procurement | High |
| Q-09 | Which reports and thresholds are essential? What historical detail is required? | Reporting scope | Medium |
| Q-10 | What staff devices, connectivity and concurrent usage are expected? Is English adequate? | Usability/performance | Medium |
| Q-11 | Who owns hosting, domain, backups, recovery, support and data retention after handover? | Deployment and sustainability | Blocking for live use |
| Q-12 | Are backdated transactions allowed? Are serial numbers, costing or purchase orders required for first release? | Ledger semantics / scope | High |

Use the proposed defaults to build synthetic demonstrations while waiting for responses. Resolve Q-01, Q-02, Q-04, Q-05 and Q-06 before locking the inventory domain and database schema; resolve authorization and migration decisions before production. Do not treat unanswered questions as verified existing processes.

## 12. Change control and next steps

- Review this document with the team, collect company feedback and maintain a requirements decision log.
- Keep requirement IDs stable; update status/priority and link related issues rather than renumbering.
- Create separate `business-rules.md`, `roles-and-permissions.md` and `acceptance-criteria.md` only when they need independent detail; designate one authoritative location for each rule and cross-link it from this SRS.
- Derive the domain model, ERD, architecture, API contracts and wireframes from the validated rules. Record unresolved choices as ADRs or open decisions.
- Track implementation and tests using GitHub issues and pull requests, with explicit acceptance criteria. Do not commit confidential interview records, real customer information or production credentials.
- Tag version 1.0 after agreed requirements baseline; update the SRS with changes throughout development.

## 13. References and provenance

1. NexaDigital, IS3200 Analysis Report, Shutter 2000 Plus (Pvt) Ltd, 2026. Sections 5, 6, 10 and interview evidence appendix. [Google Doc](https://docs.google.com/document/d/1PbykmBaf1vE7m0SPWhV1lq3i8ZnZvTuFCMyViVbl3XA/edit).
2. NexaDigital, IS3200 Strategic Report, 2026. Sections 4, 8, 9 and 10. [Google Doc](https://docs.google.com/document/d/1JdFg5rHY7UnDf1eH_fPBgAfDSNQmdUX5yAnAhD7sEzY/edit).
3. Initial company interview, summarized in the Analysis Report; unpublished project evidence.

The current live Strategic Report could not be reread because the Google Docs service returned a quota error. This draft uses the available report excerpts, retrieved Analysis Report evidence and previously agreed project scope. Reconcile against the submitted reports and any new company answers during review.

## Revision history

| Version | Date | Description | Status |
|---|---|---|---|
| 0.1.0 | 2026-11-30 | Initial proposed requirements baseline, domain controls and acceptance scenarios | Review required |
