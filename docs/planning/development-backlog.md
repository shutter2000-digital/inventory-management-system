# IMS — Development Backlog and Implementation Plan

**Version:** 0.2.0\
**Status:** Company-informed issue amendment plan for project-owner review\
**Product:** Shutter 2000 Plus (Pvt) Ltd — Inventory Management System  
**Location:** `docs/planning/development-backlog.md`  
**Scope:** IMS repository only; website and CRM are independent parallel workstreams.

## 1. Purpose and source of truth

This plan maps reviewed requirements and exact evidence to deliverable issues. Keep the `IMS-NNN` identifiers stable. The [IMS-001 issue update plan](#ims-001-issue-update-plan) records proposed changes to the existing GitHub issues. Keep status and assignments in GitHub.

Use the [company decision register](../requirements/company-validation.md), [SRS](../requirements/SRS.md), [business rules](../requirements/business-rules.md), [roles and permissions](../requirements/roles-and-permissions.md), [use cases](../requirements/use-cases.md), [system architecture](../architecture/system-architecture.md), [domain model](../architecture/domain-model.md), [database design](../architecture/database-design.md), [API design](../architecture/api-design.md) and [UI/UX design](../design/ui-ux-design.md). Use synthetic data for development and verification.

M = must deliver for full MVP; S = should deliver if core gates pass. All M issues must be accepted, not merely coded, for a full MVP claim. Optional features remain explicitly deferred if not accepted. Issue estimates and assignments are planning proposals; team confirms capacity, dependencies and review. A four-wave plan is a sequence, not a promise of four calendar weeks. Faculty Week 14 Business Plan and Week 15 presentation govern the actual deadline; confirm dates and remaining capacity. Start the Business Plan evidence log immediately.

## 2. Ownership and cross-repository capacity

| Member | IMS responsibility | Other responsibility |
|---|---|---|
| M1 | Product decisions, authorization, admin, UAT and release | Group coordination |
| M2 | Transaction kernel, inventory postings, reservations, corrections | Core IMS backend |
| M3 | Persistence, catalogue, jobs, opening support, reconciliation | Core IMS database/backend |
| M4 | SPA foundations, shared shadcn components, transactional screens | Core IMS frontend |
| M5 | Peer review of usability/accessibility when available | Website UX/UI, primary |
| M6 | Peer review of frontend when available | Website implementation, primary |
| M7 | Reports/audit UI and guide; protected time for other work | CRM toolkit, primary |
| M8 | CI, independent quality gates and deployment | Cross-repository release/testing support |

Owners drive outcomes; reviewers are suggested, not fixed; every owner writes tests. M8 is not the sole tester. M4/M2 have heavy critical-path load: split screens or posting stories into subtasks, pair M3/M2, and use M5/M6 only if website commitments allow. M7 must confirm report capacity while delivering the CRM toolkit; M4 or another available member can take report UI work. Keep one primary owner per issue, record actual contributions, and do not assert academic individual work before it happens.

## 3. Delivery waves and exit gates

| Wave | Goal | Exit evidence |
|---|---|---|
| 1 — Foundation + first vertical slice | Build, authenticate, establish verified opening, receive and read stock | IMS-018; running full-stack synthetic demo; atomic receipt and denial tests |
| 2 — Job fulfillment | Draft requirements and sign-off, immediate allocation, staged issue, verified return, approved waste and handover/cancellation | IMS-026 full-stack and concurrency evidence. Keep unsupported paths blocked and record any missing mandatory scenario. |
| 3 — Controls and reporting | Independent approvals, supported corrections/exceptions, admin, reports and audit | IMS-038; mandatory end-to-end scenarios tested; no unresolved unsafe paths |
| 4 — Hardening and delivery | Optional features only after core gate, UAT, recovery, release and evidence | IMS-045; approved release or explicitly labeled tested prototype |

Wave numbers indicate target completion, not hard start boundaries. Start CI, documentation, UX reviews and deployment evaluation in wave 1; seed interfaces and fixture/mocks while endpoints are built. Move independent work earlier when capacity permits. Split large issues into PR-sized subtasks without renumbering parent IDs. Review gate failures before starting optional work. If schedule is short, preserve correctness and security, record deferred mandatory scope as incomplete, and demonstrate a safe subset instead of claiming a complete MVP.

```mermaid
flowchart TD
  A[Scope review and foundations] --> B[Named login and permissions]
  A --> C[Catalogue and persistence]
  B --> D[Atomic transaction kernel]
  C --> D
  D --> E[Verified opening and receipts]
  E --> F[Gate 1: working slice]
  F --> G[Versioned draft jobs and job locks]
  G --> Q[Reviewed sign-off and immediate reservations]
  Q --> R[Stage job issues]
  R --> H[Returns, authorized waste and normal closure]
  H --> I[Gate 2: fulfillment]
  D --> J[Counts and independent adjustment]
  G --> K[Review bound exceptions and corrections]
  J --> K
  K --> H
  K --> L[Corrections and exceptional job decisions]
  L --> M[Gate 3: complete mandatory workflows]
  I --> M
  J --> M
  E --> N[Reports and audit]
  N --> M
  M --> O[UAT, hardening and restore]
  O --> P[Gate 4: release or tested prototype]
```

## 4. GitHub project configuration

Use the organization-level project board across IMS, website, CRM and documentation. Suggested fields: Status (Backlog, Ready, In Progress, In Review, Testing, Done, Blocked), Workstream, Epic, Wave, Priority (M/S), Size (S/M/L, estimate during planning), owner and target milestone. Use labels `ims`, `backend`, `frontend`, `database`, `security`, `testing`, `documentation`, `blocked`, `needs-company-validation`; apply only those that describe the issue. Milestones: Gate 1–4. Links: issue dependencies as GitHub relationships where supported, otherwise checklist links. Limit work in progress to one main implementation issue per person plus review; prioritize unblockers. No new repository or project board has been created by this document.

## 5. Implementation backlog

Dependencies use the `IMS-` prefix implicitly in each row. An issue may begin in parallel with a dependency only for scaffolding/mocks; integration acceptance waits for the dependency. Source ranges such as `FR-MAT-01–04` refer to existing IDs; use the original documents for exact wording. Review and size each issue before Ready.

### Wave 1

| ID / issue | Epic | Owner / reviewer | Priority | Depends on |
|---|---|---|---|---|
| IMS-001 — Baseline review and scope decisions | Foundation | M1 / M8 | M | — |
| IMS-002 — Initialize .NET solution and project references | Foundation | M2 / M3 | M | — |
| IMS-003 — Initialize PostgreSQL and EF Core migrations | Foundation | M3 / M8 | M | 002 |
| IMS-004 — Initialize React/Vite and shadcn/ui | Foundation | M4 / M1 | M | — |
| IMS-005 — CI, local setup and isolated test harness | Foundation | M8 / M2 | M | 002,003,004 |
| IMS-006 — Identity persistence and named account bootstrap | Identity | M1 / M2 | M | 002,003 |
| IMS-007 — Cookie authentication, session revocation and CSRF | Identity | M1 / M8 | M | 006 |
| IMS-008 — Permission policies and independent actor guards | Identity | M1 / M3 | M | 006,007 |
| IMS-009 — HTTP contract infrastructure and generated client | Foundation | M2 / M4 | M | 002,004 |
| IMS-010 — Login, route guards and scoped navigation | Identity | M4 / M1 | M | 004,007,008,009 |
| IMS-011 — Material catalogue, units and categories | Catalogue | M3 / M2 | M | 001,003,008 |
| IMS-012 — Supplier catalogue and references | Catalogue | M3 / M1 | M | 003,008 |
| IMS-013 — Catalogue and supplier pages | Catalogue | M4 / M3 | M | 010,011,012 |
| IMS-014 — Transaction kernel, audit and operation receipts | Integrity | M2 / M3 | M | 001,003,008,009,011 |
| IMS-015 — Opening batch approval and baseline posting | Inventory | M2 / M3 | M | 011,014 |
| IMS-016 — Stock receipts and movement history | Inventory | M2 / M3 | M | 012,014,015 |
| IMS-017 — Opening, receipt and balance UI | Inventory | M4 / M2 | M | 010,013,015,016 |
| IMS-018 — Gate 1: integrated opening-to-receipt slice | Quality | M8 / M1 | M | 005,010,017 |

#### Issue acceptance criteria

**IMS-001 — Baseline review and scope decisions**

- Traceability: SRS §11; DM-D01–04; DB-D01–05; API-D06/D09; UX-D05/06.
- Acceptance. Record Q-01–Q-12 status, source and owner, reconcile prior assumptions and carry approved samples, unresolved policy, Gate 1 impact and evidence into specifications and backlog. Company UAT and approval still gate live data and production schema decisions.

**IMS-002 — Initialize .NET solution and project references**

- Traceability: system-architecture §§3–5; NFR-07.
- Acceptance: Create Api/Application/Domain/Infrastructure and test projects targeting .NET 10; verify dependencies and build; no domain dependency on persistence or HTTP; document SDK and commands.

**IMS-003 — Initialize PostgreSQL and EF Core migrations**

- Traceability: database-design; NFR-07.
- Acceptance: Local disposable DB; one database with ims/identity/control schemas; migration runner separate from app credentials; clean create and migrate test; no live credentials.

**IMS-004 — Initialize React/Vite and shadcn/ui**

- Traceability: UX-D01; NFR-04/07.
- Acceptance: React TS strict, pinned pnpm and lockfile, shadcn preset, Tailwind tokens, Lucide, app shell, Query/router providers, test scripts; update AGENTS.md and architecture docs in same PR; record chosen primitive family.

**IMS-005 — CI, local setup and isolated test harness**

- Traceability: NFR-07; AT-10.
- Acceptance: PR pipeline runs backend build/tests, actual PostgreSQL integration tests and frontend lint/typecheck/test/build; Playwright harness with synthetic fixture; compose and .env.example; record executed commands.

**IMS-006 — Identity persistence and named account bootstrap**

- Traceability: FR-AUTH-01/03; RP-D03; API-D03.
- Acceptance: Identity stores and roles initialized; authorized bootstrap via secret configuration (no fixed passwords); no public registration; inactive accounts denied; schema matches reviewed DB contract.

**IMS-007 — Cookie authentication, session revocation and CSRF**

- Traceability: FR-AUTH-01/02; API-T01/02/20; NFR-01.
- Acceptance: Implement auth endpoints and CSRF handshake; cookie secure in production, no JWT local storage; session/role revocation enforced on next protected request; generic auth errors and rate limits; forced recovery/password change where applicable.

**IMS-008 — Permission policies and independent actor guards**

- Traceability: FR-AUTH-02; RBAC-T05–11; RP-D01/02/04.
- Acceptance: Seed reviewed permission bundles; policy per endpoint and restricted field projections; combined roles cannot self-approve or self-grant privileges; default admin no business access; denied writes have no effect.

**IMS-009 — HTTP contract infrastructure and generated client**

- Traceability: API-D01; API-T23; NFR-07.
- Acceptance: Versioned routes, Problem Details, stable codes, decimal strings and string revisions; pagination limits; OpenAPI generation and pinned TS client generation; CI detects drift; use mock contracts only until real endpoints ready.

**IMS-010 — Login, route guards and scoped navigation**

- Traceability: UI-01; UX-T01–03/17.
- Acceptance: Login/logout/password change, CSRF request handling, permission-driven shell; direct URL and API failures handled; clear forbidden cached data on revocation/logout; Operational Viewer has limited lookup.

**IMS-011 — Material catalogue, units and categories**

- Traceability: FR-MAT-01–04; FR-ADM-01; DB-D02/03; UI-04/05.
- Acceptance: Unique normalized code; exact precision; approved units; create pending-opening stock position; archive only if permitted; historical unit meaning immutable; optimistic revision; tested constraints.

**IMS-012 — Supplier catalogue and references**

- Traceability: FR-SUP-01; UI-06.
- Acceptance: Create/search/update/archive supplier; scope contact fields by permission; preserve historical links; duplicate code and stale version rejected.

**IMS-013 — Catalogue and supplier pages**

- Traceability: UI-04–06; UX-T04.
- Acceptance: Search/filter/pagination, accessible forms with units/precision/threshold and archive warnings; no balance edit field; server field errors mapped; roles enforced.

**IMS-014 — Transaction kernel, audit and operation receipts**

- Traceability: FR-STK-08; FR-AUD-01/02; BR-15; API-D02; DB-T04–06.
- Acceptance: Atomic ledger/projection/reservation/audit/receipt contract; actor-scoped key and canonical request hash; concurrent identical keys replay once; changed payload conflicts; job then sorted material locks; rollback all on failure; operation status restricted to authorized actor.

**IMS-015 — Opening batch approval and baseline posting**

- Traceability: FR-IMP-01; BR-09; UI-17; API-T18.
- Acceptance: Draft/submit/approve/reject manual batch; zero baseline explicitly established; independently approved sign-off; one baseline per material; all-or-nothing approval; normal posting blocked while pending.

**IMS-016 — Stock receipts and movement history**

- Traceability: FR-STK-01/03/04; UC-01; API-T05/08.
- Acceptance: Verified receipt with reference and supplier when applicable; multi-line all-or-none; H/R/A reflect commit; movement filtering/details; current day only; immutable movement history; real DB replay test.

**IMS-017 — Opening, receipt and balance UI**

- Traceability: UI-03/07/10/17/22; UX-T05/06/15/16.
- Acceptance: Create/submit and independently review opening; pending vs zero distinct; multi-line receipt review; explicit committed state; uncertain outcome status/same-key retry; scoped history and refetch.

**IMS-018 — Gate 1: integrated opening-to-receipt slice**

- Traceability: WF-08; AT-02/03/06/09; NFR-07.
- Acceptance: From clean clone, staff login, create material, independent zero/positive opening, receipt, lookup and audit. Demonstrate invalid quantities, duplicate receipt, rollback and direct viewer denial. Retain real test outputs; no synthetic bypass of approval.

### Wave 2

| ID / issue | Epic | Owner / reviewer | Priority | Depends on |
|---|---|---|---|---|
| IMS-019 — Job model, requirements and activation | Jobs | M3 / M2 | M | 001,011,014 for foundation. Activation integration requires 020 and Q-05. |
| IMS-020 — Reserve and release stock | Jobs | M2 / M3 | M | 014,015,019 draft persistence and locks. No dependence on a live activation endpoint. |
| IMS-021 — Reserved and unreserved stock issues | Inventory | M2 / M3 | M | 016,019,020 |
| IMS-022 — Returns, in-stock waste and post-issue waste | Inventory | M2 / M3 | M | 021 for returns and disposition foundation. Enable waste/write-off only after 028 and Q-06. |
| IMS-023 — Readiness, normal job completion and cancellation | Jobs | M3 / M1 | M | 019,020,021,022 usable returns and implemented disposition paths. Bound exceptional closure awaits 028/030. |
| IMS-024 — Job list/detail and reservation forms | Jobs | M4 / M3 | M | 010,019,020,023 |
| IMS-025 — Issue, disposition and closure screens | Inventory | M4 / M2 | M | 017,021,022,023,024 |
| IMS-026 — Gate 2: job fulfillment slice | Quality | M8 / M3 | M | 018,025 |
| IMS-027 — Counts and independent adjustments | Control | M3 / M2 | M | 014,015 |
| IMS-028 — Resolve exception and correction contracts | Control | M1 / M2 | M | 001,014 and 019/021/023/027 design inputs. Can start during foundations, before waste and exceptional paths. |

#### Issue acceptance criteria

**IMS-019 — Job model, requirements and activation**

- Traceability: FR-JOB-01/02; UC-10; DM-D04.
- Acceptance. Use the existing unique external job reference and short title with stable identity. Persist exact versioned requirements and immutable original Factory Manager-approved BOM. Attribute later approved revisions. Guard reductions below commitments and keep commercial/site details external. Implement draft persistence and job locks first. Enable sign-off/activation only with the reviewed Q-05 interaction and IMS-020.
- Foundation contract and activation delivery. Draft APIs, historical snapshots, replay and job locking are specified in [ADR-019](../adr/019-job-draft-revisions.md). Following project-owner confirmation of Q-04 (`Q04-D1`–`D4`) and Q-05 (`Q05-D1`–`D6`), atomic public runtime activation (`POST /api/v1/jobs/{id}/activate`) is delivered in [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md) under narrow `ims_runtime` column grants and triggers. Active-job approved BOM revisions and exception workflows remain separate pending scopes (IMS-028/030).

**IMS-020 — Reserve and release stock**

- Traceability: FR-JOB-03; BR-02/03; API-T10.
- Acceptance. Persist reservation rows and events, projection changes and key/replay evidence atomically after acquiring job locks before position locks. Integrate immediate partial initialization with the reviewed activation interaction and expose shortage. Explicit release/reallocation records actor and reason. Test concurrent activation/reserve, stale plans and rollback without activation or partial R.
- Implementation status and handoff. Reservation persistence, immutable `allocated`/`released` events, deferred projection triggers, read-only allocation preview, bounded reservation/event reads, explicit reserve/release and atomic two-job reallocation are recorded in [ADR-020](../adr/020-stock-reservations-and-activation-gate.md). The previously gated activation workflow is now promoted to public runtime `JobActivationCommands` (`POST /api/v1/jobs/{id}/activate`) enforcing automatic maximum initial allocation (`Q05-D2`) and optional external `signOffReference` (`Q04-D3`); see [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md).

**IMS-021 — Reserved and unreserved stock issues**

- Traceability: FR-STK-02; FR-JOB-04; BR-04; API-T09/10/12.
- Acceptance. Use explicit mixed reserved/unreserved lines, own reservation only and A for unreserved. Require approved non-job purpose. Allow gradual issues through installation, record original issue evidence and deny excess unless backed by a reviewed bounded authorization. Test exact units, concurrency and one committed operation.
- Implementation status and handoff. Implemented in `POST /api/v1/stock/issues` (`PostStockIssue`, `201 Created`, `IStockWriter.StageIssue`) with mutually exclusive `reserved`, `unreservedJob` and `unreservedNonJob` lines, explicit mixed-line postings, immutable `stock_movements.(requirement_id, issue_source)`, `stock_postings.issue_reference`, `reservation_events.issue_movement_id` (`consumed` enabled; `compensating_restore`/`compensating_release` kept fail-closed), authoritative `effectiveNetIssued` (committed job issue quantities less usable returns) wired into capacity checks and reservation reads, and `jobs.read`-scoped movement filtering, redaction, replay and recovery ([ADR-021](../adr/021-source-aware-stock-issues.md)). IMS-023 owns confirmed Q04-D4 completion and Q05-D6 automatic release of remaining reservations. IMS-024/025 build the job and stock screens on generated clients.

**IMS-022 — Returns, in-stock waste and post-issue waste**

- Traceability: FR-STK-05/06; BR-05/06; API-T11.
- Acceptance. Deliver usable returns independently with verified scoped aggregate remnants, original job/issue linkage and cumulative disposition capacity under lock. Implement controlled Director write-off against current H/R and post-issue waste with no second deduction only after reviewed Q-06/028 authority. Preserve separate replacement evidence. Test authorization, overlap, replay and no effects for unsupported paths.
- Runtime status. Verified returns and the approved D1/D2 write-off and waste backend use the shared source disposition ledger. Dedicated request and decision screens follow in IMS-031 increment B. [IMS-022 verification and handoff](../testing/ims-022-waste-writeoff.md)

**IMS-023 — Readiness, normal job completion and cancellation**

- Traceability: FR-JOB-05/06; BR-14; API-T16.
- Acceptance. Show readiness and shortages from approved version, net issues, reservations and explicit waste/replacements. Verify installation/handover for normal completion and require cancellation reason. Atomically release unused reservations, preserve issues and require explicit disposition. Deny post-terminal issues and unsupported exceptions.
- Runtime status. Readiness, ordinary closure and atomic release are implemented for the reviewed subset. IMS-024/025 build the UI on the generated contracts. IMS-026 verifies the integrated sequence and records blocked waste and exceptional closure scenarios. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

**IMS-024 — Job list/detail and reservation forms**

- Traceability: UI-11/12; UX-T09/10.
- Acceptance. Show original and approved revisions, sign-off and reviewed immediate partial/shortage flow. Use versioned conflicts and refresh. Expose Supervisor-scoped fields for authorized jobs only when the compatibility scope ships. Preserve priority decision authority.

**IMS-025 — Issue, disposition and closure screens**

- Traceability: UI-08/09/13; UX-T07/08/10.
- Acceptance. Show explicit issue allocations, reusable disposition evidence and source capacity, approved write-off, closure and same-key recovery within the operator's scope. Keep unsupported actions unavailable. Provide scoped printable slips/job summaries in the approved Q-09c increment.

**IMS-026 — Gate 2: job fulfillment slice**

- Traceability: WF-01–03/06/09; AT-01–04/07.
- Acceptance. Exercise receipt → signed-off activation with full and partial availability → phased issues → return and supported waste → handover/cancellation. Reconcile ledger, amounts, BOM provenance and projection. Verify rollback, wrong-role, concurrent reservations/issues and decimal materials. Record actual results and unresolved mandatory write-off/waste or role paths.
- Engineering evidence. The supported routine scenarios reconcile in the staff UI and the PostgreSQL ledger, including the original receipt, reserve, issue and return sequence. WF-03 and AT-04 remain blocked by Q-06 and IMS-028. IMS-027 can proceed with the accepted IMS-014 and IMS-015 dependencies and supplies the count and adjustment design for IMS-028. [Gate 2 evidence](../testing/gate-2.md)

**IMS-027 — Counts and independent adjustments**

- Traceability: FR-REC-01–04; BR-03/10; API-T13–15.
- Acceptance. Support quarterly full and monthly high-value counts. Capture physical version; observation/request do not change ledger. Distinct Director decision rechecks versions including offsetting moves, approved evidence and capacity. Deny self-approval and below-reserved effects without allocation resolution. Commit and replay once.
- Runtime handoff. Record one material per call using its current physical version and the approved stockroom counting procedure. Use the count and adjustment history to review recurring observations. The API, signed movement and audit evidence are available for IMS-026 verification and IMS-031 UI work. Q-07b confirms the count cadence and Q-03 governs live reviewer provisioning. [Stock reconciliation ADR](../adr/026-stock-counts-and-independent-adjustments.md)

**IMS-028 — Resolve exception and correction contracts**

- Traceability: API-D06/D09; DM-D05; RP-D02; UX-D05; API-T25.
- Acceptance. Resolve exact compensations and dependencies, Director write-off and post-issue waste approval, review thresholds, bounded replacements/overruns, independence and exceptional job reductions/closure. Design single-decision request persistence, current revisions, typed read scope, and audit in sync across domain/DB/API/RBAC/UI/ADRs. Review all enabled variants before IMS-022 waste, IMS-029/030 and related controls.
- Design review. Use the IMS-028 package for exact variants, the company decision questions, merged IMS-027 reconciliation, and the implementation order for IMS-022/029/030/031. API-D09 now refers to category, unit and administration edit versions. API-D06 governs these controls. [Contract proposal](../design/exception-correction-contracts.md) · [Company decision review](../requirements/ims-028-company-decisions.md)

### Wave 3

| ID / issue | Epic | Owner / reviewer | Priority | Depends on |
|---|---|---|---|---|
| IMS-029 — Approved compensating corrections | Control | M2 / M3 | M | 022,027,028 |
| IMS-030 — Bound exceptional job decisions | Jobs | M3 / M1 | M | 023,028 |
| IMS-031 — Count, adjustment, correction and exception UI | Control | M4 / M1 | M | 025,027,029,030 |
| IMS-032 — Account administration and recovery endpoints | Identity | M1 / M8 | M | 008,009 |
| IMS-033 — User admin and recovery screens | Identity | M4 / M1 | M | 010,032 |
| IMS-034 — Scoped reporting queries and dashboard | Reporting | M7 / M3 | M | 016,019,020,021,022,027 plus Q-12 for extended historical cutoff. Current/range work can start independently. |
| IMS-035 — Dashboard and report screens | Reporting | M7 / M4 | M | 010,034 |
| IMS-036 — Business and security audit API | Control | M1 / M7 | M | 014,032 |
| IMS-037 — Scoped audit viewer | Control | M7 / M1 | M | 010,036 |
| IMS-038 — Gate 3: complete mandatory workflow verification | Quality | M8 / M2 | M | 026,031,033,035,037 |

#### Issue acceptance criteria

**IMS-029 — Approved compensating corrections**

- Traceability: FR-STK-07; BR-08; UC-13; API-T17.
- Acceptance. Implement only reviewed compensation combinations with immutable source, independent decision and effective links. Preserve original BOM and valid disposition/issue/reservation dependencies. Keep H ≥ R, audit and lawful replay, with correct effective/recorded evidence.

**IMS-030 — Bound exceptional job decisions**

- Traceability: BR-14; UC-10/11; API-T25; UI-23.
- Acceptance. Bind each reviewed reduction/exceptional closure, replacement or overrun to exact job/material/quantity, approved revision, reason and decision authority. Keep original BOM intact. Enforce applicable independence and single execution, test stale, reused and self-approved attempts. Preserve all stock limits.

**IMS-031 — Count, adjustment, correction and exception UI**

- Traceability: UI-14–16/23; UX-T11–14/23.
- Acceptance. Show count/evidence version, independent Director approval from mobile, current allocation conflict and exact reviewed correction/write-off/job exception. Permit only the approved action and preserve attribution. Rejection or stale evidence produces no stock change.

**IMS-032 — Account administration and recovery endpoints**

- Traceability: FR-AUTH-03/04; UC-07; API-T04/20/22.
- Acceptance. Support named accounts and approved recovery, last-admin safeguard, no self-grant and immediate revocation. Provision approved Storekeeper/Supervisor grants only when their server scopes ship. Preserve union semantics and record grant evidence without secrets.

**IMS-033 — User admin and recovery screens**

- Traceability: UI-01/19; UX-T19.
- Acceptance. Provide scoped named account administration and reset with approved selection and safe feedback. Verify grants, stale versions and revocation. On shared device, sign-out/switch clears previous data, forms and recovery visibility. Never cache secret tokens.

**IMS-034 — Scoped reporting queries and dashboard**

- Traceability: FR-RPT-01/02; BR-13; DM-D09; API-T21.
- Acceptance. Deliver all eight Q-09 report areas, current and date-range first. Restrict operational reports to Management/Factory Manager. Show original versus revised estimates, actual issues, returns, waste, overruns and shortages. Reconcile per material/unit. Keep pending opening and null thresholds distinct. Use approved historical policy with matching H/R streams or show historical H alone.

**IMS-035 — Dashboard and report screens**

- Traceability: UI-02/18; UX-T18/22.
- Acceptance. Build scoped responsive screens with explicit current/range/history basis, thresholds and opening state, shortage/waste and original/actual comparison. Preserve filters and material units. Make keyboard and mobile views usable. Prepare authorized print layouts following Q-09c.

**IMS-036 — Business and security audit API**

- Traceability: FR-AUD-01/02; API-T22; UI-20.
- Acceptance. Define distinct business/security read permissions and recoverable typed redaction. Apply Management-only business access as interim Q-03f policy, settle company contradiction before broader scope. Capture stock changes in the same commit. Verify filters and cross-scope denial.

**IMS-037 — Scoped audit viewer**

- Traceability: UI-20; RBAC-T22.
- Acceptance. Use separately authorized read-only audit routes and typed redacted fields. Verify account admin has no default business history and Factory Manager scope follows reviewed Q-03f policy. Bound filters and export.

**IMS-038 — Gate 3: complete mandatory workflow verification**

- Traceability: AT-01–09; WF-01–10; API-T01–25; UX-T01–23.
- Acceptance. Execute applicable mandatory workflows at exact commit with evidence, including Gate 1 compatibility regressions, workflow scope/approvals, retained replay, eight reports and supported print/export/date behavior. Hold MVP-ready status if a mandatory case remains unsafe or incomplete.

### Wave 4

| ID / issue | Epic | Owner / reviewer | Priority | Depends on |
|---|---|---|---|---|
| IMS-039 — Bulk catalogue and opening CSV preview | Optional | M3 / M8 | S | 038 |
| IMS-040 — CSV report export and material trends | Reporting | M7 / M4 | Q-09c release priority | 034,035. Prioritized print can start with 025; historical/trends await reviewed cutoff. |
| IMS-041 — Security, accessibility and performance evidence | Quality | M8 / M4 | M | 038 |
| IMS-042 — Deployment, migrations, backup and restore rehearsal | Release | M8 / M3 | M | 038 |
| IMS-043 — Company UAT and adoption decision | Release | M1 / M8 | M | 038,041,042 |
| IMS-044 — User guide and business-value evidence | Release | M7 / M1 | M | 035,038 |
| IMS-045 — Release candidate, handover and academic evidence | Release | M1 / M8 | M | 041,042,043,044 and any Q-09c outputs or compatibility work required by the approved release scope. |

#### Issue acceptance criteria

**IMS-039 — Bulk catalogue and opening CSV preview**

- Traceability: FR-IMP-02; UI-21; AT-09.
- Acceptance. Optional validated preview for approved inputs. Return row errors for duplicates and precision mismatches, no effects until deliberate commit. Revalidate catalogue changes and prepare opening drafts with signed evidence and independent approval. Keep manual opening and synthetic data.

**IMS-040 — CSV report export and material trends**

- Traceability: FR-RPT-03/04; UI-18; UX-T18.
- Acceptance. Confirm Release 1 priority for Excel-compatible CSV, PDF/browser print, slips and summaries, month-end and trends. Export same authorized filters; neutralize spreadsheet formulas. Use scoped printable issue/job evidence and audit approved exports. Defer unselected formats and trend work explicitly; agree historical cutoff before historical output.

**IMS-041 — Security, accessibility and performance evidence**

- Traceability: NFR-01–04/06/08–11; API-T24; UX-T20/21.
- Acceptance. Exercise PostgreSQL concurrency, least privilege, scoped recovery and migration. Verify keyboard, zoom and Chrome/Edge, actual mobile approvals and shared-device switching in UAT. Measure separate engineering p95 target with 10 users, 1,000 materials and 50,000 movements. Record actual environment and results.

**IMS-042 — Deployment, migrations, backup and restore rehearsal**

- Traceability: NFR-05/07/10; AT-10; ADR-005.
- Acceptance. Select company-owned and funded HTTPS topology, private persistent DB, separate runtime/migration credentials and named IT owner. Automate daily PostgreSQL backups. Rehearse isolated restore, including service times, ledger/projection/replay checks, RPO ≤24 hours and agreed RTO within 4–8 business hours. Agree retention separately for operational/audit/receipt records and backup rotation.

**IMS-043 — Company UAT and adoption decision**

- Traceability: SRS §10–11; Q-01–12.
- Acceptance. Verify the actual company catalogue profile, role roster/delegations, mobile Director approval, shared sign-out, report/print priorities and signed-count category batch rehearsal. Exercise reviewed duplicate/date/exception scenarios. Record outstanding decisions, approval and measured tasks with authorized evidence. Authorized formal UAT gates release.

**IMS-044 — User guide and business-value evidence**

- Traceability: SRS §10.1; NFR-04/07.
- Acceptance. Deliver the simple role-specific operating guide with tested workflows and synthetic screenshots. Conduct a 1–2 hour hands-on session before go-live. Record training, lookup/report timing evidence where authorized and distinct academic outcomes.

**IMS-045 — Release candidate, handover and academic evidence**

- Traceability: SRS §10; phases 5–6.
- Acceptance. Tag the tested candidate and document approved access, company hosting and maintenance ownership, migrations, recovery rehearsal, retention, guide/training and remaining limitations. Establish signed opening after authorization, targeting first-of-month after readiness. Provide labeled demonstration if company authorization or readiness is unavailable.

## 6. Definition of ready and done

**Ready:** acceptance criteria are concrete; owner and reviewer identified; dependencies satisfied or clearly scheduled; required contract and permissions understood; synthetic test input identified; unresolved company questions flagged. Stock-affecting work must identify affected transaction/lock order, balance invariants, operation key and audit effect. Never resolve unknown company requirements by silently changing code.

**Done:** relevant code reviewed, acceptance demonstrated with reproducible checks, CI passed, docs/ADR/OpenAPI/migrations updated where impacted, no secrets/real records, tests include negative paths and authorization, and results linked. UI mocks are not proof of working stock transactions. A merged PR does not constitute successful company UAT. Link the actual issue in commits/PR and list any check not run. Keep append-only history and no direct balance editing. Every stock posting demonstrates idempotency, atomicity, decimal precision and nonnegative invariants. Independent approvers must be distinct people even with multiple roles. If an issue fails, return to In Progress or Blocked, not Done.

## 7. Decision gates

| Gate | Required resolution | Owner and timing |
|---|---|---|
| Q-03, RP-D04, API-D04 | Review Storekeeper delegation, Supervisor fields/job scope and Factory Manager audit access. | M1/company owner before associated permission rollout. |
| Q-04/05, DM-D04 | Define evidence for Factory Manager sign-off and select immediate allocation interaction. | M3/M2 with Factory Manager before IMS-019 activation acceptance. Draft work can proceed. |
| Q-06, API-D06, DM-D05, UX-D05 | Approve bounded write-off, waste/replacement/overrun/closure and compensation cases. | M1/M2/M3 in IMS-028 before enabling affected IMS-022/029/030/031 paths. |
| Q-07, RP-D02 | Verify signed count-sheet mapping, category splits, observation/posting dates, distinct Director and readiness. | M1/M3 before IMS-043/045 approval. |
| Q-08, API-D10 | Decide duplicate warning/block, normalization and exceptional delivery scope. | M1/M2 with company owner before receipt change. |
| Q-09/12, API-D08 | Agree formats, printed documents and historical priorities, then confirm backdating type/window, authority and reporting cutoffs. | M1/M2/M7 before affected output or late-entry behavior. |
| Q-10/11 | Verify actual devices, operating training and company-owned recovery, retention and support. | M8/M1/company before live authorization. |

Review behavior changes with their updated specifications, guards and regression evidence. Continue unrelated synthetic work while a specific policy remains open.

## 8. Verification and evidence plan

| Layer | Owner | Evidence |
|---|---|---|
| Domain | Feature owner | BR-T01–18 and domain scenarios, exact quantities and lifecycle |
| DB integration | M2/M3 with M8 | DB-T01–20; real PostgreSQL, migrations, locks, all-or-none postings, replay, disposition capacity, count staleness |
| API | M1/M2/M3/M7 | API-T01–25; permissions, DTOs, errors, contract and revision guards |
| UI/E2E | M4/M7 with M8 | UX-T01–27 and WF-01–14, including mobile approvals, role scopes and safe recovery |
| UAT/release | M1/M8, company-authorized users | AT-01–10; actual acceptance, performance evidence, restore, training, signed decisions |

Track scenario ID, fixture/version, date, environment, expected outcome, actual outcome, pass/fail/not run, evidence link, defect and reviewer. Do not mark a test pass until executed. Optional scenario subsets are labeled not implemented if deferred. Keep sensitive logs and evidence private. Use `docs/testing/` for test plans/results and central project-documentation for sanitized cross-solution academic evidence, not duplicate source-of-truth technical specs. Measure baseline and post-adoption stock lookup/report time, accuracy and delay measures only with authorized comparable observations. No assumed savings or improvement percentages.

## IMS-001 issue update plan

Reviewed [IMS-001](https://github.com/shutter2000-digital/inventory-management-system/issues/1) and the existing foundation through IMS-018. Use the existing issues below with the revised acceptance text in section 5. The project owner reviews the proposals before editing follow-up issues or board metadata. Preserve existing IDs and completed Gate 1 evidence.

| Issues reviewed | Proposed tracking updates |
|---|---|
| [019](https://github.com/shutter2000-digital/inventory-management-system/issues/19), [020](https://github.com/shutter2000-digital/inventory-management-system/issues/20), [021](https://github.com/shutter2000-digital/inventory-management-system/issues/21) | Split 019 foundation versus activation acceptance. Make 020 depend on draft storage/locks and gate activation on its integrated atomic reservation path or reviewed alternative. Include the staged issue and bounded overrun gates in 021. |
| [022](https://github.com/shutter2000-digital/inventory-management-system/issues/22), [023](https://github.com/shutter2000-digital/inventory-management-system/issues/23), [024](https://github.com/shutter2000-digital/inventory-management-system/issues/24), [025](https://github.com/shutter2000-digital/inventory-management-system/issues/25), [026](https://github.com/shutter2000-digital/inventory-management-system/issues/26) | Track routine returns separately from write-off/post-issue approval. Add handover, cancel disposition, shortage and projection tests. Gate role-specific UI on the relevant scopes. Tie print priority to Q-09c and record partial verification blockers. |
| [027](https://github.com/shutter2000-digital/inventory-management-system/issues/27), [028](https://github.com/shutter2000-digital/inventory-management-system/issues/28), [029](https://github.com/shutter2000-digital/inventory-management-system/issues/29), [030](https://github.com/shutter2000-digital/inventory-management-system/issues/30), [031](https://github.com/shutter2000-digital/inventory-management-system/issues/31) | Strengthen distinct Director control, exact request types, evidence, quantity/revision and dependence on reviewed Q-06 policy. Complete 028 design before enabling these paths, independently of 023 implementation. |
| [032](https://github.com/shutter2000-digital/inventory-management-system/issues/32), [033](https://github.com/shutter2000-digital/inventory-management-system/issues/33) | Add approved role provisioning, revocation, scoped recovery and shared named workstation verification. |
| [034](https://github.com/shutter2000-digital/inventory-management-system/issues/34), [035](https://github.com/shutter2000-digital/inventory-management-system/issues/35), [036](https://github.com/shutter2000-digital/inventory-management-system/issues/36), [037](https://github.com/shutter2000-digital/inventory-management-system/issues/37), [038](https://github.com/shutter2000-digital/inventory-management-system/issues/38) | Require eight operational report areas and separate redacted audit. Review historical and release output policy. Prove cross-scope regression and all applicable mandatory paths. |
| [039](https://github.com/shutter2000-digital/inventory-management-system/issues/39), [040](https://github.com/shutter2000-digital/inventory-management-system/issues/40) | Keep import optional. Amend 040 to handle Q-09c prioritized CSV/PDF/print and material trends. Make only the agreed outputs release dependencies. |
| [041](https://github.com/shutter2000-digital/inventory-management-system/issues/41), [042](https://github.com/shutter2000-digital/inventory-management-system/issues/42), [043](https://github.com/shutter2000-digital/inventory-management-system/issues/43), [044](https://github.com/shutter2000-digital/inventory-management-system/issues/44), [045](https://github.com/shutter2000-digital/inventory-management-system/issues/45) | Capture phone approval/shared workstation, rehearsal timestamps and integrity, named company ownership and record retention. Require signed count readiness and guide/training evidence before live use. |

### Proposed follow-up issues

**Least-privilege Storekeeper operations and Supervisor allocation lookup.** High priority for Gate 2 and company-role rollout. Depends on Q-03 field/delegation approval and IMS-008/010/012/016/017. Phase the Gate 1 side independently of jobs. The Supervisor job projection additionally depends on IMS-019/020. Acceptance includes routine linked receipts with an active supplier selector, authorized preparation/returns/maintenance only, minimum result and recovery scope, availability and approved job allocation projection for Supervisors, and deny-by-default supplier contacts, unrelated history, reports and approvals. Regression includes combined roles, revocation, archive, data/cache isolation, direct API and Gate 1 opening-to-receipt.

**Repeat delivery-reference safeguards.** High priority for the first company receipt rollout, with Gate 1 re-verification. Depends on IMS-016/017/018 and Q-08 policy. Acceptance includes same-supplier normalized detection for new keys, preserved evidence, reviewed warning/block or bound override, split and genuine supplier-less cases, archived supplier and historical collision handling, and useful scoped feedback for parallel writers. Regression includes actual stock/audit rollback, authorized exact replay, distinct suppliers, migration with prior rows and supported legacy receipts.

**Controlled late stock entry and historical date compatibility.** High priority before enabling late production posting, planned Gate 3/4 with Gate 1 regression. Depends on Q-12 policy, IMS-016, IMS-028 for applicable approval contract, and IMS-034 for reporting semantics. Acceptance includes agreed transaction types, roles/window, reason and approval bound to exact evidence, closed-period/age behavior, separately attributable dates and current stock validation. Verify same-key replay across midnight and policy rollout, approval/commit timestamps, no stock effects for denied attempts, and matched H/R historical cutoffs. Keep current-day operation while the new policy is pending.

### Recommended next sequence

Gate 2 now has durable jobs, activation and reservations, source-aware issues, verified reusable returns, readiness, and ordinary closure. IMS-024 provides staff job and reservation screens. IMS-025 provides source-aware issue, reusable return and ordinary closure screens with [workflow evidence](../testing/ims-025.md). IMS-026 follows with integrated verification. IMS-028/030 review Q-06 exceptions. Storekeeper and Supervisor roles, Q-08 duplicate references and Q-12 late posting each need a separate review. [Gate 2 readiness assessment](../requirements/company-validation.md#gate-2-transaction-readiness) · [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

## 10. Suggested issue template

```markdown
## Outcome
[One independently verifiable capability]

## Traceability
- Planning ID: IMS-NNN
- Requirement / rule / use case / test: ...
- Design document: ...

## Dependencies
- [ ] Related issue ...

## Acceptance criteria
- [ ] Normal flow
- [ ] Negative and permission checks
- [ ] Integrity / replay / concurrency where relevant
- [ ] Relevant tests and docs updated

## Validation and evidence
- Commands and actual outcomes:
- Remaining risks / company decision:
- Reviewer:
```

## Revision history

| Version | Change |
|---|---|
| 0.1.0 | Initial implementation backlog and gated delivery plan from existing design specifications. Proposed ownership and relative waves; no remote issue creation or tested implementation. |
| 0.2.0 | 2026-12-06 | Reviewed IMS-019–045, reconciled dependencies and proposed focused Gate 1 compatibility scopes. |
