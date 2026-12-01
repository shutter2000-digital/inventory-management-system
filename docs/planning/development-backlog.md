# IMS — Development Backlog and Implementation Plan

**Version:** 0.1.0  
**Status:** Proposed team planning baseline; not an approved sprint commitment  
**Product:** Shutter 2000 Plus (Pvt) Ltd — Inventory Management System  
**Location:** `docs/planning/development-backlog.md`  
**Scope:** IMS repository only; website and CRM are independent parallel workstreams.

## 1. Purpose and source of truth

Translate the nine existing specifications into implementable, testable GitHub issues. This is an execution plan, not a replacement for the requirements or architecture. Stable `IMS-NNN` IDs are planning identifiers, not actual GitHub issue numbers. GitHub issues should link to this baseline and the precise requirement and test IDs. Keep status and assignee on the shared organization project board once issues exist; do not maintain competing status lists in Markdown.

Authoritative design inputs (all currently draft or proposed): [SRS](../requirements/SRS.md), [business rules](../requirements/business-rules.md), [roles and permissions](../requirements/roles-and-permissions.md), [use cases](../requirements/use-cases.md), [system architecture](../architecture/system-architecture.md), [domain model](../architecture/domain-model.md), [database design](../architecture/database-design.md), [API design](../architecture/api-design.md), [UI/UX design](../design/ui-ux-design.md). The original AGENTS.md predates the selection of shadcn/ui; update it through IMS-004, including reconciling the old conditional reservation wording with the current proposed MVP and its company-validation gate. No real company data or production access before approval.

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
| 2 — Job fulfillment | Requirements, reservations, issues, returns, waste and closure | IMS-026; full-stock workflow and concurrency tests, counts and contract decisions progressing alongside |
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
  F --> G[Jobs, reservations and issues]
  G --> H[Returns, waste and normal closure]
  H --> I[Gate 2: fulfillment]
  D --> J[Counts and independent adjustment]
  H --> K[Reviewed exception and correction contract]
  J --> K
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
- Acceptance: Record Q-01–12 status and owner; explicitly mark provisional single-location, precision, reservation and independent approval rules; seek approved sample inputs; no production schema freeze before scope review.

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
| IMS-019 — Job model, requirements and activation | Jobs | M3 / M2 | M | 011,014 |
| IMS-020 — Reserve and release stock | Jobs | M2 / M3 | M | 014,015,019 |
| IMS-021 — Reserved and unreserved stock issues | Inventory | M2 / M3 | M | 016,019,020 |
| IMS-022 — Returns, in-stock waste and post-issue waste | Inventory | M2 / M3 | M | 021 |
| IMS-023 — Readiness, normal job completion and cancellation | Jobs | M3 / M1 | M | 019,020,022 |
| IMS-024 — Job list/detail and reservation forms | Jobs | M4 / M3 | M | 010,019,020 |
| IMS-025 — Issue, disposition and closure screens | Inventory | M4 / M2 | M | 017,021,022,023,024 |
| IMS-026 — Gate 2: job fulfillment slice | Quality | M8 / M3 | M | 018,025 |
| IMS-027 — Counts and independent adjustments | Control | M3 / M2 | M | 014,015 |
| IMS-028 — Resolve exception and correction contracts | Control | M1 / M2 | M | 001,019,023,027 |

#### Issue acceptance criteria

**IMS-019 — Job model, requirements and activation**

- Traceability: FR-JOB-01/02; UC-10; DM-D04.
- Acceptance: Unique external job ref; draft/active lifecycle, versioned requirement changes and exact units; prevent reductions below commitments unless approved exception implemented; no customer/payment ERP data.

**IMS-020 — Reserve and release stock**

- Traceability: FR-JOB-03; BR-02/03; API-T10.
- Acceptance: Partial reservations allowed; R changes without physical movement; release records reason/events; locks prevent double allocation; H10/R3/A7 example; reject unavailable material and wrong job.

**IMS-021 — Reserved and unreserved stock issues**

- Traceability: FR-STK-02; FR-JOB-04; BR-04; API-T09/10/12.
- Acceptance: Explicit allocations and mixed lines; consume own reserved quantity only; unreserved limited to available; authorized non-job purpose; transaction commits once; concurrent issue test H10 two requests of 6 only one succeeds.

**IMS-022 — Returns, in-stock waste and post-issue waste**

- Traceability: FR-STK-05/06; BR-05/06; API-T11.
- Acceptance: Original issue linkage and cumulative disposition capacity under lock; usable return restores stock once, no automatic reserve; in-stock waste reduces usable H; post-issue waste has no second physical deduction; concurrency tests.

**IMS-023 — Readiness, normal job completion and cancellation**

- Traceability: FR-JOB-05/06; BR-14; API-T16.
- Acceptance: Readiness uses net issued/reservations/shortfall with explicit waste; reconciled normal completion/cancellation releases remaining R in same transaction; reason recorded; terminal issues denied; historical permitted return retained; unsupported exception blocked pending IMS-028.

**IMS-024 — Job list/detail and reservation forms**

- Traceability: UI-11/12; UX-T09/10.
- Acceptance: State-driven actions; requirements, readiness, partial reserve/release; expectedVersion; explicit conflicts and refresh; no promise of installation readiness.

**IMS-025 — Issue, disposition and closure screens**

- Traceability: UI-08/09/13; UX-T07/08/10.
- Acceptance: Explicit reserved/unreserved line allocations, source issue capacity, reasons, review and same-key recovery; show committed H/R/A; no unsupported exceptional action; terminal state and history visible.

**IMS-026 — Gate 2: job fulfillment slice**

- Traceability: WF-01–03/06/09; AT-01–04/07.
- Acceptance: Full-stack receive 10, reserve 3, issue 3, return 1, record waste separately; release/cancel/normal close scenarios; shortage and concurrent writes; reconcile ledger and projection; fixture variations for decimal materials.

**IMS-027 — Counts and independent adjustments**

- Traceability: FR-REC-01–04; BR-03/10; API-T13–15.
- Acceptance: Count captures physicalVersion at observation; no ledger change on count/request; distinct reviewer; approval locks and rechecks physical version even offsetting movements; reject below-reserved conflict; approve and post atomically; decision replay once.

**IMS-028 — Resolve exception and correction contracts**

- Traceability: API-D06/D09; DM-D05; RP-D02; UX-D05; API-T25.
- Acceptance: Review exact supported compensation combinations, reservation restoration/release and dependent records; design bound job exception request/decision storage, read DTOs, revision fields and independent approver; amend domain/DB/API/RBAC/UI/ADRs together; unsupported cases fail closed. Team sign-off required before IMS-029/030.

### Wave 3

| ID / issue | Epic | Owner / reviewer | Priority | Depends on |
|---|---|---|---|---|
| IMS-029 — Approved compensating corrections | Control | M2 / M3 | M | 022,027,028 |
| IMS-030 — Bound exceptional job decisions | Jobs | M3 / M1 | M | 023,028 |
| IMS-031 — Count, adjustment, correction and exception UI | Control | M4 / M1 | M | 025,027,029,030 |
| IMS-032 — Account administration and recovery endpoints | Identity | M1 / M8 | M | 008,009 |
| IMS-033 — User admin and recovery screens | Identity | M4 / M1 | M | 010,032 |
| IMS-034 — Scoped reporting queries and dashboard | Reporting | M7 / M3 | M | 016,020,022,027 |
| IMS-035 — Dashboard and report screens | Reporting | M7 / M4 | M | 010,034 |
| IMS-036 — Business and security audit API | Control | M1 / M7 | M | 014,032 |
| IMS-037 — Scoped audit viewer | Control | M7 / M1 | M | 010,036 |
| IMS-038 — Gate 3: complete mandatory workflow verification | Quality | M8 / M2 | M | 026,031,033,035,037 |

#### Issue acceptance criteria

**IMS-029 — Approved compensating corrections**

- Traceability: FR-STK-07; BR-08; UC-13; API-T17.
- Acceptance: Implement reviewed correction combinations only; original immutable; independent decision and exact compensation links; reject unsafe dependent issues/returns/reservations; preserve H>=R; audit and replay protection.

**IMS-030 — Bound exceptional job decisions**

- Traceability: BR-14; UC-10/11; API-T25; UI-23.
- Acceptance: Implement agreed proposal for requirement reduction/exceptional closure with exact payload, current revision, separate approver and single decision; no reusable bypass; approval and effects atomic; test stale and self approval.

**IMS-031 — Count, adjustment, correction and exception UI**

- Traceability: UI-14–16/23; UX-T11–14/23.
- Acceptance: Count observation/version retained; independent queue and review; stale evidence requires recount; below-reserved shows conflict; no arbitrary reversal; exact approved job proposal visible; rejection no stock change.

**IMS-032 — Account administration and recovery endpoints**

- Traceability: FR-AUTH-03/04; UC-07; API-T04/20/22.
- Acceptance: Named user create/status/roles/reset completion; secure one-use recovery delivered via approved channel; last admin protection and no self-grant; revoke access on deactivation/change; audit without secrets; revision guards.

**IMS-033 — User admin and recovery screens**

- Traceability: UI-01/19; UX-T19.
- Acceptance: Permission-scoped user list/create/roles/status/reset initiation and recovery completion; confirmation/reason where required; no secrets in logs or cached lists; handle stale versions and denied operations.

**IMS-034 — Scoped reporting queries and dashboard**

- Traceability: FR-RPT-01/02; BR-13; DM-D09; API-T21.
- Acceptance: Balance, movements, job usage and discrepancies; historical as-of H/R reconstructed from event histories or explicitly limit availability if unavailable; per-material/unit totals; low threshold on available; pending opening separate; scope and pagination tested.

**IMS-035 — Dashboard and report screens**

- Traceability: UI-02/18; UX-T18/22.
- Acceptance: shadcn tables/cards, filtered views, clear current vs as-of, shortages, no sum of unlike units, loading/empty/error; keyboard access; review with M4 to reuse shared components.

**IMS-036 — Business and security audit API**

- Traceability: FR-AUD-01/02; API-T22; UI-20.
- Acceptance: Separate permission scopes, typed redacted details, actor/time/entity/action filters, immutable API; audit stock writes in same commit; no secrets or unauthorized cross-scope detail.

**IMS-037 — Scoped audit viewer**

- Traceability: UI-20; RBAC-T22.
- Acceptance: Separate routes and redacted details; server pagination and filters; no edit or export beyond explicit permission; verify admin cannot read business audit by default.

**IMS-038 — Gate 3: complete mandatory workflow verification**

- Traceability: AT-01–09; WF-01–10; API-T01–25; UX-T01–23.
- Acceptance: All applicable M scenarios executed and recorded, including controls, correction/exception decisions, operation recovery, reports and access; compare expected vs actual; no unapproved bypass; unresolved mandatory scenario prevents MVP-ready claim.

### Wave 4

| ID / issue | Epic | Owner / reviewer | Priority | Depends on |
|---|---|---|---|---|
| IMS-039 — Bulk catalogue and opening CSV preview | Optional | M3 / M8 | S | 038 |
| IMS-040 — CSV report export and material trends | Optional | M7 / M4 | S | 038 |
| IMS-041 — Security, accessibility and performance evidence | Quality | M8 / M4 | M | 038 |
| IMS-042 — Deployment, migrations, backup and restore rehearsal | Release | M8 / M3 | M | 038 |
| IMS-043 — Company UAT and adoption decision | Release | M1 / M8 | M | 038,041,042 |
| IMS-044 — User guide and business-value evidence | Release | M7 / M1 | M | 035,038 |
| IMS-045 — Release candidate, handover and academic evidence | Release | M1 / M8 | M | 041,042,043,044 |

#### Issue acceptance criteria

**IMS-039 — Bulk catalogue and opening CSV preview**

- Traceability: FR-IMP-02; UI-21; AT-09.
- Acceptance: Bounded CSV preview, row errors and normalized duplicates, no commit on preview; catalogue creates revalidated atomically; opening prepared as draft, approval still mandatory; no real company data in test.

**IMS-040 — CSV report export and material trends**

- Traceability: FR-RPT-03/04; UI-18; UX-T18.
- Acceptance: Authorized export with same filters; neutralize spreadsheet formula injection; material/unit grouped trends; export access audited; defer explicitly if capacity limited.

**IMS-041 — Security, accessibility and performance evidence**

- Traceability: NFR-01–04/06/08–11; API-T24; UX-T20/21.
- Acceptance: Run real PostgreSQL concurrency/negative tests, scoped data checks, browser keyboard/zoom and Chrome/Edge smoke tests; measure routine API p95 under 10 users, 1k materials/50k movements; record actual environment and failures; no invented results.

**IMS-042 — Deployment, migrations, backup and restore rehearsal**

- Traceability: NFR-05/07/10; AT-10; ADR-005.
- Acceptance: Company-approved topology candidate; HTTPS same origin, private DB, distinct runtime/migration credentials; reproducible staging from clean clone; daily backup plan; isolated restore and integrity check; record actual RPO/RTO evidence against provisional 24h/4h targets.

**IMS-043 — Company UAT and adoption decision**

- Traceability: SRS §10–11; Q-01–12.
- Acceptance: Conduct authorized staff walkthrough with synthetic or approved data, obtain decisions on outstanding rules/roles/units/locations, record feedback and measured tasks; document sign-off or remaining blockers; prototype-only if no permission.

**IMS-044 — User guide and business-value evidence**

- Traceability: SRS §10.1; NFR-04/07.
- Acceptance: Role-specific guide with actual screenshots, lookup/receipt/issue/reconciliation instructions, baseline protocol and evaluation evidence; distinguish intended value from measured outcomes; contribute IMS evidence to Business Plan without duplicating separate CRM work.

**IMS-045 — Release candidate, handover and academic evidence**

- Traceability: SRS §10; phases 5–6.
- Acceptance: Tag tested candidate, document versions, migrations, access owner, training, support, recovery and known issues; company approval + verified opening required before live data/production; otherwise deliver labeled demonstration and plan. Evidence links to central project-documentation, no secrets.

## 6. Definition of ready and done

**Ready:** acceptance criteria are concrete; owner and reviewer identified; dependencies satisfied or clearly scheduled; required contract and permissions understood; synthetic test input identified; unresolved company questions flagged. Stock-affecting work must identify affected transaction/lock order, balance invariants, operation key and audit effect. Never resolve unknown company requirements by silently changing code.

**Done:** relevant code reviewed, acceptance demonstrated with reproducible checks, CI passed, docs/ADR/OpenAPI/migrations updated where impacted, no secrets/real records, tests include negative paths and authorization, and results linked. UI mocks are not proof of working stock transactions. A merged PR does not constitute successful company UAT. Link the actual issue in commits/PR and list any check not run. Keep append-only history and no direct balance editing. Every stock posting demonstrates idempotency, atomicity, decimal precision and nonnegative invariants. Independent approvers must be distinct people even with multiple roles. If an issue fails, return to In Progress or Blocked, not Done.

## 7. Open decisions and change gates

| Gate | Required resolution | Owner / when |
|---|---|---|
| Q-01/02/04/05/06, DB-D01/02 | Actual measurement units/remnants, stock locations, job card/reference and allocation acceptance. Synthetic single location is provisional. | M1/M3; before freezing physical schema; IMS-001 |
| RP-D02, Q-03/07 | Distinct approved actors, actual opening procedure, zero baseline/new item burden, sign-off and evidence. No auto-self-approval. | M1; validate before live data; IMS-015/027/043 |
| API-D06, DM-D05, UX-D05 | Explicit compensation dependency handling; exact bound job exception proposals, read DTOs, revision and decision persistence. | M1/M2/M3; IMS-028 before implementing 029/030/affected UI |
| API-D09 | Category, unit, user and job version mappings with guarded updates. | M3/M1; before respective update endpoints |
| API-D02 | Canonical request hash, stored outcome and replay authorization, retention, recovery behavior. | M2/M3; IMS-014 before postings |
| UX-D01 | shadcn/ui chosen; one primitive family, light semantic palette and accessible defaults; pin tooling; update AGENTS.md. | M4; IMS-004 |
| Q-08/09/10/12 | Supplier fields, report cutoff and thresholds, device/language expectations, posting date policy. | M1/M7; before corresponding acceptance |
| Q-11, ADR-005 | Hosting, data retention, account/recovery owner, backup/restore ownership and approved access. | M8/M1; staging evaluation early, production gate |

Keep an ADR per consequential decision (see system architecture ADR-001–007). Revise affected requirements, domain, DB, API, UI and tests in the same reviewed change when policy changes. Unresolved decisions block only the affected capability or production gate, not unrelated synthetic development. Unsupported exceptions remain disabled, and absence of a mandatory approved path is a release limitation rather than a successful test.

## 8. Verification and evidence plan

| Layer | Owner | Evidence |
|---|---|---|
| Domain | Feature owner | BR-T01–18 and domain scenarios, exact quantities and lifecycle |
| DB integration | M2/M3 with M8 | DB-T01–20; real PostgreSQL, migrations, locks, all-or-none postings, replay, disposition capacity, count staleness |
| API | M1/M2/M3/M7 | API-T01–25; permissions, DTOs, errors, contract and revision guards |
| UI/E2E | M4/M7 with M8 | UX-T01–23 and WF-01–10; real full stack, accessible forms and recovery |
| UAT/release | M1/M8, company-authorized users | AT-01–10; actual acceptance, performance evidence, restore, training, signed decisions |

Track scenario ID, fixture/version, date, environment, expected outcome, actual outcome, pass/fail/not run, evidence link, defect and reviewer. Do not mark a test pass until executed. Optional scenario subsets are labeled not implemented if deferred. Keep sensitive logs and evidence private. Use `docs/testing/` for test plans/results and central project-documentation for sanitized cross-solution academic evidence, not duplicate source-of-truth technical specs. Measure baseline and post-adoption stock lookup/report time, accuracy and delay measures only with authorized comparable observations. No assumed savings or improvement percentages.

## 9. First development session

1. Create the planning folder and commit this document. Confirm the existing GitHub org/repo and project board; no changes have been made remotely.
2. Confirm wave-1 owners, issue dependencies and actual schedule; record outstanding company decisions and send the short validation list. Avoid production schema freeze until key domain scope questions resolved.
3. Start IMS-001, 002 and 004 in parallel; M8 prepares CI/test scaffold, then IMS-003 and 005. Choose supported package versions and commit lockfiles; verify actual runtime compatibility rather than using floating versions.
4. Create the auth/catalogue contract PRs; seed synthetic user and material fixtures with secure local credentials, not real accounts. Start first working slice using an independently approved opening (including explicit zero) rather than silently treating all materials as initialized.
5. Hold an integrated demo at Gate 1. Review failures and update the backlog before expanding the stock engine. Website and CRM continue in their own repos; central project board tracks all workstreams.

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
