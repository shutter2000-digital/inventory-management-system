# Software Requirements Specification — Inventory Management System

**Organization:** Shutter 2000 Plus (Pvt) Ltd  
**Project:** NexaDigital — IS3200 Go-Digital Project  
**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Company-informed requirements baseline with open implementation policies\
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
- Deliver a responsive English web application with mobile approvals, training and company-owned handover.

### 1.2 Source and status conventions

| Code | Meaning |
|---|---|
| E1 | Initial company interview (primary evidence summarized in the Analysis Report). |
| E2 | IS3200 Analysis Report, especially sections 5, 6 and 10. |
| E3 | IS3200 Strategic Report, especially sections 4, 8 and 10. |
| E4 | Engineering control or proposed design. See the decision register for implementation choices under review. |
| E5 | Sanitized company answers Q-01–Q-12 recorded in the [IMS-001 decision register](company-validation.md). |

**Priority.** M = Must have for MVP, S = Should have if capacity permits, C = Could have after MVP, X = Out of scope. Evidence codes identify the source of each requirement. E5 links to company input, with confirmed requirements and open policies identified by decision ID. Company UAT and authorization for live use remain release gates.

## 2. Scope

| Area | MVP | Deferred or excluded |
|---|---|---|
| Access | Named staff accounts, authorization, account administration | Customer accounts, public stock access, SSO unless requested |
| Inventory | Catalogue, receipts, issues, returns, waste, adjustments and reconciliation in one usable-stock position per material | Barcode/QR, warehouses, bins, transfers, installation-site, finished-goods and scrap inventories, batch/lot and serial tracking |
| Jobs | Unique existing external job reference and short title, signed-off versioned material requirements, immediate reservation, staged issue, completion and cancellation | Customer/site details, quotations, order management, payments, invoicing and BOM estimation |
| Supply | Supplier records, delivery references and low-stock review | Automated purchasing, supplier portals, payment processing |
| Reporting | Eight operational report areas in FR-RPT-02, with current stock and date ranges first | Costing, valuation, advanced analytics and automated email alerts. Output and historical priorities are in Q-09c |
| Data migration | Verified physical-count baseline and independent manual opening | Historical reconstruction, unattended imports. Bulk preview is optional |
| Delivery | Responsive online English web application, secure deployment, backup, user guide and training | Native mobile or offline applications and public website/CRM integration |

One logical usable-stock position per material covers the confirmed factory scope (Q-02). Physical storage areas remain outside the stock model. The website and CRM toolkit are separate workstreams.

## 3. Stakeholders and permissions

Business duties below describe the company target. [Roles and permissions](roles-and-permissions.md#3-company-responsibilities) records the target and the exact Gate 1 grants separately. All access depends on the current named account, authorized roles and resource scope.

| Responsibility | Reviewed access and actions |
|---|---|
| Directors and General Manager | Stock and reports, supplier contacts, management audit. Authorized Directors independently approve opening, count adjustments and applicable write-offs/wastage. Two Working Directors can cover independent decisions. |
| Factory Manager | Catalogue/supplier maintenance, supplier contacts and reports, routine posting, opening preparation, BOM sign-off, allocation priority, release/reallocation and applicable overrun authority. Audit conflict and exceptional approval limits remain open. |
| Storekeeper or designated Assistant Manager | Routine receipts and issues. Authorized returns, opening preparation and maintenance in a narrower proposed role. Contact/report access and exact delegation remain open. |
| Production and Site Supervisor | Read-only stock availability and job allocation for approved scope. No supplier detail, full stock history, audit, reports or posting. Exact field and job scope remain open. |
| System Administrator | Managing Director or designated IT consultant manages staff accounts, resets and role assignments. Business access requires its own approved grants. |
| Workshop worker or technician | Physical work is recorded by an authorized named operator. No individual application account required. |

Independent approval is enforced against the persisted requester/preparer even for combined roles. Shared workstations use separate named accounts and safe sign-out/switching. No public registration. See Q-03, Q-06 and Q-10 for policy and test gates.

## 4. Functional requirements

Each requirement has a stable ID, priority, evidence basis and acceptance criterion. Implementations should use these IDs in issue descriptions, test names and pull requests. All enforcement must occur on the server, not just in the frontend.

### 4.1 Identity and access

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-AUTH-01 | Allow active staff accounts to authenticate and sign out securely. | M / E1,E4 | Valid credentials establish an authenticated session; invalid or disabled accounts do not. Sign-out invalidates the applicable session. |
| FR-AUTH-02 | Enforce server-side permission and field scope for every operation, report and recovery action. | M / E1,E4,E5 | Supervisor receives only authorized availability and allocation. Storekeeper can post authorized stock without receiving restricted contacts. Direct cross-scope requests are denied. |
| FR-AUTH-03 | Allow authorized administrators to create, activate, deactivate and assign roles to accounts. | M / E4 | Disabled users lose access; prior transaction authors remain identifiable. |
| FR-AUTH-04 | Provide a controlled password reset/recovery procedure. | M / E4 | Authorized recovery resets access without exposing existing passwords; action is audited. |

### 4.2 Materials and suppliers

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-MAT-01 | Maintain unique internal material codes with separate codes for significant specification differences, and a name, category, base unit, active status and optional notes. | M / E1,E3,E4,E5 | Codes stay unique across history. The catalogue can classify company material types using the Q-01 categories. |
| FR-MAT-02 | Enforce approved per-material base units and precision. Use at most two decimal places for company continuous measurements and normally integers for count units. Staff convert purchases before posting. | M / E1,E4,E5 | Pieces reject fractions under their configured precision and continuous company inputs follow the unit and material configuration. The engineering model preserves existing valid exact quantities. |
| FR-MAT-03 | Let authorized Directors/Factory Manager configure optional per-material thresholds in the base unit. | M / E3,E4,E5 | Mark low stock at available ≤ threshold. Distinguish pending opening, absent threshold and zero threshold. |
| FR-MAT-04 | Archive materials without removing their historical movements. | M / E4 | A material with a nonzero balance, outstanding reservations or unresolved stock transaction cannot be archived; archived items are excluded from new routine transactions. |
| FR-SUP-01 | Maintain supplier code, name, contact person, phone, email, notes and active status. Limit contacts to approved Management/Factory Manager scope. | M / E1,E3,E5 | Posting staff can select applicable suppliers under approved scope. Detail is restricted and historical links survive archiving. |

### 4.3 Receipts, stock issues and movement ledger

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-STK-01 | Post verified usable receipts with material, quantity, effective business date, actor and delivery note/invoice reference. Link the supplier or capture a genuine emergency exception reason. Detect repeated supplier delivery evidence separately from retries. | M / E1,E3,E5 | Usable quantity updates on-hand once. A new request with repeated evidence gets the reviewed warning or block. The current-day restriction stays until Q-12 policy is implemented. |
| FR-STK-02 | Post stock issues linked to a job or approved non-job purpose, with quantity and actor. | M / E1,E3 | Issuing 3 unreserved units from 10 available leaves 7 on hand; invalid quantities or insufficient availability are rejected. |
| FR-STK-03 | Display current on-hand, reserved and available quantities by material. | M / E1,E3 | Balances reflect committed transactions and active reservations, including a refresh after posting. |
| FR-STK-04 | Provide permission-scoped movement history filtered by effective date, material, type, job and supplier as supported. | M / E1,E3,E5 | Authorized users can trace movement references, timestamps and actors. Filters and results respect supplier and role scope. |
| FR-STK-05 | Record reusable returns linked to an original issue and job/purpose. | M / E3,E4 | Returning a previously issued usable quantity increases on-hand and available stock once while reservations stay at their prior quantity. The original issue limits cumulative returns. |
| FR-STK-06 | Record in-stock damage through controlled Director-approved write-off, and record post-issue waste against the original issue and job under the applicable approval policy. | M / E1,E3,E4,E5 | A valid approved in-stock write-off decreases H once. A post-issue disposition preserves H and is bounded by effective original issue capacity. Pending approval policy is tracked under Q-06. |
| FR-STK-07 | Prevent direct editing or deletion of posted movements; use controlled correction transactions. | M / E4 | Original records remain visible and reversals reference the original movement and reason. |
| FR-STK-08 | Make posting atomic and resistant to duplicate submissions and concurrent overselling. | M / E4 | Repeating the same submission creates one movement; concurrent issues cannot consume more available stock than exists. |

### 4.4 Jobs and reservations

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-JOB-01 | Maintain a unique existing external job reference, short title/reference, internal identity and lifecycle state for externally confirmed jobs. | M / E1,E3,E5 | Staff can find the existing reference and cannot duplicate it. Customer, site, quotation and advance details remain external. |
| FR-JOB-02 | Record versioned material requirements in approved base units and preserve the original Factory Manager-approved BOM. | M / E1,E3,E4,E5 | Trace the approved baseline, revisions and separately authorized replacement/overrun. Reductions below net issued plus reservations require a reviewed bounded exception. |
| FR-JOB-03 | Reserve immediately once the confirmed job and approved requirements are ready. Allow partial reservations, show shortage and support authorized priority, release and reallocation. | M / E3,E4,E5 | Allocating 3 out of 10 available changes H/R/A to 10/3/7. Release restores A. Atomic activation (`Q05-D1`–`D5`) allocates `min(required, available)` per eligible line and omits zero-allocation reservations. |
| FR-JOB-04 | Issue reserved material to its associated job and consume the reservation atomically. | M / E3,E4 | Issuing the 3 reserved units leaves on-hand 7, reserved 0 and available 7. |
| FR-JOB-05 | Show job material readiness and shortfall using requirements, net issue and reservations. | M / E3,E4 | A job requiring 5 units with 2 issued and 1 reserved shows 2 still unallocated; no automatic promise of delivery is made. |
| FR-JOB-06 | Complete only after installation and customer handover. Reconcile usage and release outstanding reservations automatically on completion or cancellation. | M / E3,E4,E5 | Terminal transition clears remaining R atomically, preserves issued quantities and explicit return/waste records, and records cancellation reason or authorized exception. |

The confirmed lifecycle uses Draft, Active, Completed and Cancelled. IMS Draft represents an externally confirmed job after measurements, quotation, acceptance and the required advance. Authenticated Factory Manager digital sign-off (optional external reference; self-prepared draft approval allowed per `Q04-D2`) commits BOM approval, automatic maximum initial allocation and activation atomically (`Q05-D1`–`D3`). Only active jobs may receive new reservations or issues. Ordinary completion uses Factory Manager digital authorization after supervisor handover confirmation (`Q04-D4`, IMS-023), and authorized returns or corrections retain their original links on terminal jobs.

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
| FR-RPT-02 | Provide current stock, low stock, receipts by range, issues by range, job consumption, job shortages, returns/wastage, and discrepancies/adjustments to authorized Management and Factory Manager users. | M / E1,E3,E5 | Reconcile ledger quantities. Show original approved estimates, revisions, actual issues, returns and waste by job. Prioritize current/range views and label any historical scope with an explicit cutoff and date basis. |
| FR-RPT-03 | Show incoming receipts and consumption trends by material without summing unlike units. | S / E1,E3 | Quantities for pieces, lengths and volumes are not combined into a misleading total. |
| FR-RPT-04 | Deliver authorized Excel-compatible data and PDF/printable reporting, including issue slips and job material summaries, in the agreed Release 1 priority. CSV satisfies the spreadsheet format. | S / E1,E4,E5 pending Q-09c priority | Export/print respects report and document scope, filters and quantities. CSV prevents formula injection. Native XLSX is optional. |
| FR-IMP-01 | Establish a verified manual opening from a complete physical count using signed count-sheet references and independent Director approval. | M / E1,E3,E5 | An atomic batch establishes each material once, includes verified zero where appropriate, and distinguishes observation, effective and recorded dates. Previous records are external archives. |
| FR-IMP-02 | Provide bulk catalogue/opening import preview and validation with row-level errors. | S / E1,E4 | Duplicate material codes and invalid units are flagged before commit; invalid data does not partially post stock. |

### 4.7 Audit and administration

| ID | Requirement | Priority / basis | Acceptance criterion |
|---|---|---|---|
| FR-AUD-01 | Record stock postings, adjustments, permission changes, account changes and significant catalogue changes. | M / E3,E4 | An authorized reviewer can identify actor, action, timestamp, entity and relevant before/after information. |
| FR-AUD-02 | Restrict immutable business and security audit views by independent scope. | M / E4,E5 | Unauthorized access and edits are rejected. Security audit is restricted to designated administration. Use the proposed Management-only business audit scope pending the Q-03/Q-09 conflict decision. |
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
| BR-06 | In-stock damage reduces usable on-hand only through controlled Director-approved write-off. Post-issue waste references the original issue and job as a disposition with no second deduction. Q-06 governs remaining approval and threshold choices. |
| BR-07 | All quantities use the material's base unit and declared precision. Do not silently convert units; conversion rules, if approved, must be explicit. Store decimal quantities without binary floating-point rounding errors. |
| BR-08 | Posted movements are immutable to application users. Corrections require a linked compensating transaction, reason and approval where applicable; reject corrections that violate current stock constraints or unresolved dependent transactions. |
| BR-09 | A verified physical count precedes independently approved manual opening. Record signed count-sheet evidence and one establishment per material, including explicit zero, with separate observation, effective and recorded dates. Later differences require attributable adjustments. |
| BR-10 | Adjustments require authorized reason and current count/reconciliation evidence. A distinct authorized Director approves and posts in one transaction. |
| BR-11 | Effective business date is separate from recorded UTC timestamp, approval and commit time. Use Asia/Colombo for business dates. New stock postings currently require the current business date. The Q-12 delayed-entry change awaits approved scope, authority, evidence and historical reporting semantics. |
| BR-12 | Master-data changes must not reinterpret historic quantities. Base unit/precision changes after movement history require controlled migration or a new material identity. |
| BR-13 | Low stock is available ≤ configured threshold. Warnings are advisory and carry no automatic purchase or scheduling commitment. |
| BR-14 | Completion after installation and handover, and cancellation with a reason, release remaining reservations atomically after reconciliation or an approved bound exception. Past issues require explicit disposition and remain attributable. |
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
| Job | Stable internal ID, unique external job reference, short title/reference and status |
| JobMaterialRequirement | Job, version, material, exact base-unit quantity, original approved BOM, attributable approved revisions and separate bound exception evidence |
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
    A[Externally confirmed job] --> B[Prepare BOM and obtain Factory Manager sign-off]
    B --> D[Allocate available stock immediately using reviewed activation flow]
    D --> E[Show remaining shortages]
    E --> G[Issue covered material as needed]
    G --> H[Record returns or waste if applicable]
    H --> I[Reconcile job usage]
    I --> J[Close job and release remaining reservations]
```

| Use case | Actor | Normal outcome | Exception |
|---|---|---|---|
| UC-01 Receive stock | Authorized Storekeeper or Factory Manager | Verified usable receipt and evidence posted | Invalid or repeated evidence, date and quantity handled by applicable policy |
| UC-02 Allocate material | Factory Manager | Immediate full or partial reservation with any shortage visible | Stale or excessive allocation rejected, with no over-reservation |
| UC-03 Issue material | Authorized operator | Issue and reservation update committed together | Insufficient available/reserved quantity rejected |
| UC-04 Return or record waste | Authorized operator | Disposition recorded against issue or current stock | Invalid source/excess quantity rejected |
| UC-05 Reconcile physical stock | Counter and approver | Count and approved adjustment recorded | Stale count or allocation conflict requires resolution |
| UC-06 Review stock status | Management/Factory Manager or restricted Supervisor | Operational views scoped to the role | Supervisor receives only approved availability and job allocation |
| UC-07 Manage accounts | System administrator | Account/role changes audited | Unauthorized assignment rejected |

## 8. Non-functional requirements

Numeric targets below are proposed engineering acceptance targets, not measured company workload or service commitments. Confirm with stakeholders and revise through version control.

| ID | Requirement | Proposed verification |
|---|---|---|
| NFR-01 Security | Authentication, server-side authorization, secure password hashing or approved identity provider, TLS in production, secret management, secure sessions and input validation. | Test unauthorized API access, invalid input and session lifecycle; review configuration. |
| NFR-02 Integrity | Stock writes are atomic, concurrent-safe, idempotent and auditable. | Integration tests with real database, duplicate requests and concurrent issue attempts. |
| NFR-03 Performance | Engineering target is 2 seconds p95 for routine reads/posts in a declared environment with 10 concurrent synthetic users, 1,000 materials and 50,000 movements. Company expects roughly 2–4 concurrent users and 15–30 transactions/day. | Run a repeatable load test and report the environment and measured results. |
| NFR-04 Usability | Responsive and keyboard-operable forms with explicit units and statuses. Usable Director approval on mobile and safe named-account switching on shared hardware. | Walk through routine staff flows and approvals on actual authorized devices during UAT. |
| NFR-05 Recovery | Company-owned operation with automated daily PostgreSQL backups, RPO ≤24 hours and RTO within 4–8 business hours. Final retention policy by record class is pending within the stated approximately 5–7 year minimum expectation. | Restore an isolated backup, record backup/recovery timestamps, integrity and service restoration, and verify the agreed business-hour target. |
| NFR-06 Privacy | Collect minimal staff/supplier/job data; no real customer data in demo or public repository. Restrict logs, exports and backups. | Review field inventory and access rules; use synthetic fixtures. |
| NFR-07 Maintainability | Modular application, reproducible setup, versioned migrations, automated tests, CI checks, ADRs and API documentation. | Clean clone builds and tests successfully using documented commands. |
| NFR-08 Compatibility | Support online desktop Chrome/Edge, laptops and responsive smartphone review/approval. Shared workstations use named accounts. | Browser smoke tests and actual staff device acceptance during UAT. |
| NFR-09 Reliability | Do not display successful stock posting until committed. Network loss must result in a clear failure/unknown status and safe retry. | Simulate request interruption and repeat with same operation identifier. |
| NFR-10 Observability | Record application errors and operational health without exposing secrets or unnecessary personal information. | Inspect health check and sanitized log output. |
| NFR-11 Localization | English online interface with unambiguous Asia/Colombo business dates and quantity/unit labels. | Verify timestamp conversion, date boundaries and staff comprehension. |

## 9. External interfaces and technical constraints

- Responsive English web UI for authorized stock, jobs, reconciliation, reports and administration, including mobile approval.
- Application API: authenticated operations with explicit validation and predictable error responses. Specific endpoints and request/response contracts belong in the API design.
- Database: persistent relational storage, migrations and transactional stock controls.
- Authorized Excel-compatible CSV and PDF/print outputs follow Q-09c. Optional import uses validated drafts against signed opening evidence.
- No public website, CRM, payment or accounting integration is required in the MVP.
- The engineering baseline uses React/TypeScript, ASP.NET Core/.NET 10, EF Core, PostgreSQL, Docker, and GitHub Actions in a modular monolith. Production topology requires company approval.

## 10. Acceptance and release criteria

| ID | Acceptance scenario | Traceability |
|---|---|---|
| AT-01 | Receive, reserve, issue and return synthetic stock; reconcile all three quantities after every event. | FR-STK-01–05, FR-JOB-03–04, BR-01–05 |
| AT-02 | Reject negative, zero, excessive and invalid-precision quantities; no ledger change on failure. | FR-MAT-02, FR-STK-02, BR-03, BR-07 |
| AT-03 | Two parallel issues exceeding available stock cannot both succeed; duplicate request posts only once. | FR-STK-08, BR-15, NFR-02 |
| AT-04 | Verify that in-stock write-off requires the approved Director path, then deduct once. Bound post-issue waste by original issue without a second deduction. | FR-STK-06, BR-05–06 |
| AT-05 | Count, approve or reject adjustment; verify stale count handling and conflict with reservations. | FR-REC-01–04, BR-10 |
| AT-06 | Verify direct API and UI scope for Storekeeper, Supervisor and Administrator. Exercise combined grants, revocation, protected recovery and independent approval. | FR-AUTH-02, FR-REC-02, Q-03, NFR-01 |
| AT-07 | Verify atomic initial partial allocation under the chosen Q-05 workflow. Complete after handover or cancel, release remaining reservations and explicitly reconcile issued material. | FR-JOB-03/06, BR-14 |
| AT-08 | Reconcile all eight scoped operational reports and correctly distinguish current versus historical quantities, with archived links retained. | FR-RPT-01–02, FR-MAT-04, Q-09/12 |
| AT-09 | Approve a manual category batch with independent Director and signed counts. Establish verified zero once, keep pending distinct, and reject invalid import if offered. | FR-IMP-01–02, BR-09 |
| AT-10 | Demonstrate isolated restore objectives, reproducible build, user guide and a 1–2 hour staff training session before go-live. | NFR-05/07, Q-10/11 |

Release gates:

1. **Development/demo:** agreed MVP rules, synthetic data, successful automated and scenario tests; no production claims.
2. **Company UAT.** Authorized staff exercise agreed workflows and record approval or blockers. Confirm role and field grants, catalogue configuration, signed opening evidence and date, required reports and print outputs, and mobile approval on actual devices.
3. **Production handover.** Obtain company authorization, establish opening, configure ownership and restore operations, name support owners, and complete training. If live use is unavailable, deliver a labeled tested prototype.

### 10.1 Business value measurement

Compare like-for-like stock lookup time, report preparation time, sample stock accuracy and recorded material-related delays before/after authorized adoption. Document sample sizes and observation periods. No improvement percentage or financial saving is assumed in advance.

## 11. Company validation and open policies

The supplied responses are now recorded in the [decision register](company-validation.md). The Q IDs remain stable.

| ID | Reviewed outcome | Remaining decision or release dependency |
|---|---|---|
| Q-01 | Categories, unique codes, configured units/manual conversion and operating precision | Approve catalogue configuration and any count precision exceptions before cutover |
| Q-02 | One usable-stock position per material | Keep factory workflow within this scope |
| Q-03 | Named responsibilities, independent approval, Supervisor and Storekeeper scope changes | Delegations, exact fields and Factory Manager business audit contradiction |
| Q-04 | Confirmed minimal external job identity, preparation and FM approval (`Q04-D1`), self-prepared BOM approval (`Q04-D2`), authenticated digital sign-off with optional external reference (`Q04-D3`) and FM completion authority (`Q04-D4`) | Runtime activation and ordinary completion are implemented. Live role reconciliation remains under Q-03. [Activation ADR](../adr/022-confirmed-job-activation-and-sign-off.md) · [Closure ADR](../adr/024-job-readiness-and-normal-closure.md) |
| Q-05 | Confirmed atomic activation (`Q05-D1`), automatic maximum initial allocation (`Q05-D2`), full/partial/mixed/zero support (`Q05-D3`), explicit later allocation (`Q05-D4`), reservation protection (`Q05-D5`) and closure auto-release (`Q05-D6`) | Activation, source-aware issues and terminal auto-release are implemented. [Activation ADR](../adr/022-confirmed-job-activation-and-sign-off.md) · [Closure ADR](../adr/024-job-readiness-and-normal-closure.md) |
| Q-06 | Reusable returns, aggregate fit-checked remnants, approved write-offs and source-linked waste | Approval boundaries, threshold, independence and overrun/replacement authority |
| Q-07 | Manual verified opening and physical count schedule | Category drill, signed count sheets and authorized first-of-month cutover |
| Q-08 | Verified receipt, supplier scope and repeated delivery evidence safeguard | Warn/block, normalization, exceptions and migration compatibility |
| Q-09 | Eight report areas and available-based threshold | CSV/PDF/print and month-end/trend priority, audit policy via Q-03 |
| Q-10 | English responsive web, shared named sessions, print requests, training | Mobile and shared-workstation UAT, print priority via Q-09 |
| Q-11 | Company-owned cloud, daily backup and measurable recovery objectives | Provider, target within range, retention by class and support owner |
| Q-12 | Occasional late posting and confirmed Release 1 exclusions | Dates, permissions, evidence, approvals and historical cutoff policy |

Use the [recommended implementation sequence](company-validation.md#gate-2-transaction-readiness) and [backlog amendments](../planning/development-backlog.md#ims-001-issue-update-plan). Activate jobs, enable restricted posting or open live use only when their respective design and verification gates are met.

## 12. Change control and next steps

- Record subsequent company decisions in the register and apply them to specifications, backlog and UAT together.
- Keep requirement IDs stable; update status/priority and link related issues rather than renumbering.
- Use [business rules](business-rules.md), [roles and permissions](roles-and-permissions.md) and [use cases](use-cases.md) for detailed operational requirements.
- Derive the domain model, ERD, architecture, API contracts and wireframes from the validated rules. Record unresolved choices as ADRs or open decisions.
- Track implementation and tests using GitHub issues and pull requests, with explicit acceptance criteria. Do not commit confidential interview records, real customer information or production credentials.
- Version the agreed baseline and record later changes with their approvals and release evidence.

## 13. References and provenance

1. NexaDigital, IS3200 Analysis Report, Shutter 2000 Plus (Pvt) Ltd, 2026. Sections 5, 6, 10 and interview evidence appendix. [Google Doc](https://docs.google.com/document/d/1PbykmBaf1vE7m0SPWhV1lq3i8ZnZvTuFCMyViVbl3XA/edit).
2. NexaDigital, IS3200 Strategic Report, 2026. Sections 4, 8, 9 and 10. [Google Doc](https://docs.google.com/document/d/1JdFg5rHY7UnDf1eH_fPBgAfDSNQmdUX5yAnAhD7sEzY/edit).
3. Initial company interview, summarized in the Analysis Report as unpublished evidence.
4. Supplied Q-01–Q-12 company responses summarized in the [IMS-001 decision register](company-validation.md).

The initial 0.1.0 draft used the available Strategic Report excerpts because the live document could not be reread at that time. IMS-001 is based on the supplied company responses and current repository evidence.

## Revision history

| Version | Date | Description | Status |
|---|---|---|---|
| 0.1.0 | 2026-11-30 | Initial proposed requirements baseline, domain controls and acceptance scenarios | Historical |
| 0.2.0 | 2026-12-06 | Company confirmation and scope/implementation reconciliation | Open policies tracked through IMS-001 |
