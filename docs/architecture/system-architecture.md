# IMS — System Architecture

**Organization:** Shutter 2000 Plus (Pvt) Ltd  
**Project:** NexaDigital — IS3200 Go-Digital Project  
**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Gate 1 engineering baseline and reconciled company target\
**Canonical path:** `docs/architecture/system-architecture.md`

## 1. Purpose and design drivers

This document defines the internal IMS architecture. The [SRS](../requirements/SRS.md), [business rules](../requirements/business-rules.md), [roles](../requirements/roles-and-permissions.md), [use cases](../requirements/use-cases.md) and [company decision register](../requirements/company-validation.md) define the reviewed scope. [Gate 1 verification](../testing/gate-1.md) records the exercised engineering baseline. Later workflows require their own implementation and evidence.

The company confirmed one usable-stock position per material, named staff, an online responsive English UI, verified manual opening and immediate job reservation when approved requirements are ready. The modular monolith, PostgreSQL transaction boundary and immutable physical ledger apply to both the Gate 1 implementation and Gate 2 design. Role changes, approval scopes, receipt evidence and dates have specific open policies.

### 1.1 Quality attributes and decisions

| Driver | Architectural response | Traceability |
|---|---|---|
| Atomic stock operations | Single PostgreSQL database and transaction boundary; immutable movement history and transactional balance projection | FR-STK-07/08, BR-01–03, BR-15, NFR-02 |
| Prevent double allocation and disposition | Explicit reservation and issue references, serialized conflicting updates and domain validation | FR-JOB-02–06, FR-STK-05/06, BR-02–06 |
| Current authorization | Current server sessions, permission policies, scoped projections and independent approval | FR-AUTH-01–04, NFR-01, RBAC-T01–25 |
| Low operating complexity | Modular monolith, browser client, one relational database, repeatable deployment | NFR-07/08 |
| Reliable operation over unstable networks | Durable operation identifiers; explicit uncertain outcomes; safe retry | NFR-09, BR-15 |
| Useful and trustworthy reports | Reconciled read models, explicit units, date cutoffs and scoped exports | FR-RPT-01–04 |
| Sustainable handover | Automated backups, documented restoration, named hosting/support ownership | NFR-05/06/07/10 |

## 2. Architecture style and scope boundaries

Adopt a modular monolith with pragmatic Clean Architecture boundaries. The backend is one deployable ASP.NET Core process, organized by business capability within four projects. The React SPA and API have independent build artifacts; production should expose them through a single HTTPS origin. A single PostgreSQL instance is sufficient for the proposed workload. Scale and split components only when measurements or approved requirements justify it.

| Alternative | Assessment |
|---|---|
| Simple unstructured layered CRUD | Fast initial setup, but direct mutable stock CRUD and rules scattered across endpoints create integrity and maintenance risks. Reject an unstructured design. |
| Modular monolith | Selected proposal. Clear feature ownership, in-process calls, atomic transactions and straightforward deployment. |
| Microservices | Unnecessary for the initial workload; distributed consistency, identity and infrastructure increase project effort. Defer. |
| Full event sourcing/CQRS infrastructure | Not required. Use an append-only business ledger plus transactional projections and simple command/query separation, not an event store or separate read database. |

No public registration, customer portal, supplier portal, payment processing, accounting, automated purchasing, public website integration or CRM integration is in scope. No required message broker, Redis, Kubernetes, distributed transaction coordinator, offline sync or native mobile app. Future integrations should use explicit authorized interfaces rather than sharing internal tables.

## 3. System context and containers

```mermaid
flowchart LR
    Staff[Authorized company staff] -->|Browser over HTTPS| IMS[IMS web application]
    IMS -->|Approved import / export| Files[Company-managed spreadsheets]
    IMS -->|Manual business references| Jobs[Existing job cards and deliveries]
    IMS -->|Authorized handover / recovery| Ops[Company-appointed operator]
    Suppliers[Suppliers] -. Existing business channels .-> Staff
    Customers[Customers] -. Existing business channels .-> Staff
    Site[Separate website prototype]
    CRM[Separate CRM toolkit]
```

```mermaid
flowchart TB
    Browser[React SPA in staff browser] -->|HTTPS same origin| Proxy[Reverse proxy / static host]
    Proxy -->|Static assets and SPA fallback| Assets[Built frontend assets]
    Proxy -->|API routes| Api[ASP.NET Core REST API]
    Api --> App[Application use cases]
    App --> Domain[Domain rules and entities]
    Api -->|Composition root| Infra[Infrastructure adapters]
    Infra -->|Implements application ports| App
    Infra -->|EF Core / PostgreSQL provider| Db[(PostgreSQL)]
    Db -->|Scheduled protected backup| Backups[(Backup storage)]
```

The browser cannot connect directly to PostgreSQL. The proxy must route API paths before SPA fallback, so unknown API routes return API errors rather than HTML. Static assets can be served by the backend or a reverse proxy; this is a packaging choice, not a second business service. No business records should be cached by a CDN or service worker by default. Suppliers and customers interact with staff outside the IMS.

## 4. Technology stack

The table describes the target stack. See the [foundation setup](../../README.md) for the tooling and checks installed in this repository and the [development backlog](../planning/development-backlog.md) for the planned application capabilities.

| Layer | Choice | Rationale |
|---|---|---|
| Frontend | React, TypeScript (strict), Vite | Internal SPA, typed feature modules, simple build and hosting |
| Client routing | React Router | Layout, routes, access-aware navigation |
| Server state | TanStack Query | Query caching, explicit invalidation, loading/error handling; never authoritative stock |
| Forms | React Hook Form and Zod (proposed) | Typed form handling and client-side feedback; server revalidates |
| UI styling | Tailwind CSS and shadcn/ui with Radix UI primitives ([ADR-008](../adr/008-radix-shadcn-ui.md)) | Semantic tokens and accessible controls in the operations console |
| Backend | C# / ASP.NET Core Web API on .NET 10 | Typed contracts, middleware, built-in DI, authorization and mature testing |
| Persistence | EF Core with Npgsql provider compatible with selected EF version | Relational mapping, explicit transactions and migrations |
| Identity | ASP.NET Core Identity with cookie authentication and server-side session validation | Framework credential handling, staff provisioning, revocation |
| Database | PostgreSQL (supported major, pinned during setup) | Exact numeric quantities, constraints, transaction isolation and row locking |
| API contract | REST JSON, OpenAPI; generated TypeScript client/types | Single contract, validation and predictable errors |
| Backend testing | xUnit, ASP.NET Core integration test host, Testcontainers for PostgreSQL | Domain tests plus real database integration and security tests |
| Frontend testing | Vitest, React Testing Library, Playwright | Component and end-to-end workflows |
| Local environment | Docker Compose; pnpm lockfile | Consistent DB and development setup |
| CI/CD | GitHub Actions | Build, test and package checks; manual production release authorization |

Use straightforward feature handlers and explicit mapping. Optional import uses approved manual opening drafts. CSV satisfies Excel-compatible export, with PDF and print priority under Q-09c. Review dependencies before selecting format tooling.

## 5. Backend design

### 5.1 Project boundaries and dependency direction

```mermaid
flowchart TD
    Api[Inventory.Api] --> Application[Inventory.Application]
    Api --> Infrastructure[Inventory.Infrastructure]
    Infrastructure --> Application
    Infrastructure --> Domain[Inventory.Domain]
    Application --> Domain
```

Arrows indicate compile-time project references. Domain has no dependency on ASP.NET Core, EF Core, HTTP, application handlers or infrastructure. Application depends on Domain, defines use-case ports and does not expose EF entities or IQueryable to HTTP. Infrastructure implements application ports and maps domain/persistence data. API is the composition root and wires dependencies; business behavior must not leak into controllers, middleware or the proxy. Unit tests target domain/application; integration tests exercise the API and persistence together.

| Project | Responsibilities | Must not contain |
|---|---|---|
| Inventory.Domain | Entities/value objects, quantity validation, stock and job invariants, lifecycle transitions, domain errors | HTTP, EF mappings, role claims, file parsing |
| Inventory.Application | Commands/queries, permission and resource checks, orchestration, idempotency and transaction ports, DTOs and result models | HTTP-specific status codes, database provider-specific queries in handlers |
| Inventory.Infrastructure | DbContext, EF configuration, migrations, PostgreSQL locking/transaction adapters, Identity stores, audit persistence, optional import/export adapters | Business decisions bypassing application/domain rules |
| Inventory.Api | Endpoints/controllers, binding and serialization, auth middleware, Problem Details mapping, OpenAPI, DI and health endpoints | Direct mutable stock CRUD or business rules embedded in endpoints |

### 5.2 Capability boundaries

Organize feature folders across the appropriate layers; not every capability requires a separate aggregate or folder in every project. Maintain a single database context or explicitly shared database transaction for operations spanning multiple capability records. Keep one owner for each business record and invoke application services rather than duplicating rules.

| Capability | Owns / coordinates | Requirements |
|---|---|---|
| Identity and access | Accounts, sessions, predefined role bundles, permissions, security audit | FR-AUTH-01–04, FR-AUD-01/02 |
| Catalogue | Materials, codes, units, categories, archive rules, thresholds | FR-MAT-01–04, FR-ADM-01 |
| Suppliers | Supplier master and delivery references; no purchase workflow | FR-SUP-01, FR-STK-01 |
| Inventory | Receipts, issues, returns, in-stock waste, movement ledger, balance projection | FR-STK-01–08 |
| Jobs | Job state, material requirements, reservation lifecycle, issue linkage, usage and exceptions | FR-JOB-01–06 |
| Reconciliation | Physical counts, opening approval, adjustment and correction requests, posting through inventory | FR-REC-01–04, FR-IMP-01, FR-STK-07 |
| Reporting | Stock lookup, movement history, job usage, discrepancies, dashboard and optional exports | FR-RPT-01–04 |
| Audit and data exchange | Scoped append-only business/security history, validated import staging, authorized exports | FR-AUD-01/02, FR-IMP-01/02 |

Avoid separate independently committed transactions per module. A reserved issue crosses Inventory and Jobs, and approval crosses Reconciliation and Inventory; their records must commit together. Reports read data without changing it.

## 6. Repository organization

This is the target repository structure. The [repository README](../../README.md) documents the initialized paths and commands.

```text
inventory-management-system/
├── AGENTS.md
├── README.md
├── .env.example
├── .github/workflows/
├── frontend/
│   ├── src/
│   │   ├── app/                     # router, layouts, providers
│   │   ├── features/
│   │   │   ├── auth/
│   │   │   ├── dashboard/
│   │   │   ├── materials/
│   │   │   ├── stock-movements/
│   │   │   ├── suppliers/
│   │   │   ├── jobs/
│   │   │   ├── reconciliation/
│   │   │   ├── reporting/
│   │   │   ├── audit/
│   │   │   └── users/
│   │   ├── components/              # shared accessible UI
│   │   └── lib/                     # API client, utilities, generated types
│   ├── tests/
│   └── package.json
├── backend/
│   ├── Inventory.slnx
│   ├── src/
│   │   ├── Inventory.Api/
│   │   ├── Inventory.Application/
│   │   ├── Inventory.Domain/
│   │   └── Inventory.Infrastructure/
│   └── tests/
│       ├── Inventory.UnitTests/
│       └── Inventory.IntegrationTests/
├── tests/e2e/
├── infra/
│   ├── compose.yaml
│   └── deployment/                 # added when target is chosen
└── docs/
    ├── requirements/
    ├── architecture/
    │   ├── system-architecture.md
    │   ├── domain-model.md
    │   ├── database-design.md
    │   ├── api-design.md
    │   └── deployment.md
    ├── adr/
    ├── design/
    ├── testing/
    └── user-guide/
```

Within Domain and Application, use feature folders such as `Inventory`, `Jobs`, `Catalogue`, `Reconciliation` and `Identity` as needed; keep shared abstractions minimal. Application feature folders group commands/queries, contracts and validators. Infrastructure groups persistence mappings, migrations, identity, audit and adapters. API groups endpoints by feature. Do not create interfaces for every class solely to imitate a pattern. A repository abstraction should express a domain-specific persistence need rather than a universal generic CRUD wrapper.

## 7. Transaction architecture and inventory consistency

### 7.1 Authoritative records and projections

Use the committed physical ledger for H and active reservation records/events for R, with A derived as H − R. One lockable position per material covers the confirmed factory scope. Writes maintain the projection transactionally. Reconstruct historical availability from matched event streams.

Use exact C# decimals and PostgreSQL `numeric` with scale checks through six places. Configure company units with at most two decimal places for continuous measures and normally integers for counts (Q-01). Validate submitted scale before persistence. Transport decimal strings and display server-calculated quantities and comparable units. Human material codes and external job references are separate from stable internal identities.

### 7.2 Atomic command processing

```mermaid
sequenceDiagram
    actor Staff
    participant UI as React SPA
    participant API as API / auth
    participant App as Application handler
    participant DB as PostgreSQL
    Staff->>UI: Review and submit stock issue
    UI->>API: Command + operation ID
    API->>App: Validated identity and input
    App->>DB: Begin, lock and revalidate the staff account, then claim operation ID
    App->>DB: Lock affected records in canonical order
    App->>DB: Re-read permissions, state and balances
    alt Valid and authorized
        App->>DB: Append movements, consume reservation, update projection and audit
        App->>DB: Persist operation outcome and commit
        App-->>API: Committed result
        API-->>UI: Success and committed quantities
    else Invalid or conflicting
        App->>DB: Roll back
        API-->>UI: Safe validation / conflict response
    end
```

Default proposal: PostgreSQL READ COMMITTED with explicit row locks for write contention. Every writer of stock, jobs, requirement/disposition limits, and relevant approvals must use the same transaction and lock protocol. Use a pre-created balance row when each material is created (including zero balance). Lock job rows before affected material balance rows, both in sorted stable ID order; then lock dependent reservation, issue/disposition or approval records in a defined order. For operations spanning multiple jobs/materials, determine the complete affected set first. Revalidate it after locking; if changed, abort and retry the whole transaction rather than extending lock order ad hoc. Catalogue archive/unit changes and stock posting must coordinate on the same material lock. Count/approval and correction must use the same protocol. Job closure locks the job and all affected material rows before releasing reservations. All writes require fresh state read inside the transaction, not data from a previous UI query. The exact SQL and version columns belong in database design; verify deadlock behavior in integration tests.

Verified receipts lock positions, materials, categories, units and the linked supplier, and verify durable opening before staging. Add the reviewed Q-08 supplier-scoped duplicate evidence guard after an authorized committed replay check and inside the locked new receipt path. A supplier ID survives archive. Check existing evidence before any new database uniqueness mechanism. Stock balance/history pages use PostgreSQL Repeatable Read for a consistent page; Gate 1 Operational Viewer receives a separate code-based projection. [Receipt ADR](../adr/018-stock-receipt-evidence-and-visibility.md)

IMS-014 provides the shared executor, authorized recovery, exact stock planner and PostgreSQL position/material locks. IMS-019 adds draft identity, immutable requirement revisions and real job roots to the same lock plan. IMS-020 adds durable `ims.reservations` and immutable `ims.reservation_events`, `IStockWriter.StageReservations` (advancing `stock_positions.version` once per affected material while preserving `on_hand` and `physical_version`, including net-zero cross-job reallocations), dependent-row locking (immutable `job_requirements` read under the locked parent `jobs` rows without granting `UPDATE` on `job_requirements` to `ims_runtime`, and owned `reservations` locked with `FOR NO KEY UPDATE`), deferred commit-time reconciliation triggers, read-only draft allocation previews, and runtime reserve/release/reallocate commands. Following confirmed Q-04/Q-05 policy (`Q04-D1`–`D4`, `Q05-D1`–`D6`), `JobActivationCommands` (`POST /api/v1/jobs/{id}/activate`) commits atomic BOM approval, automatic maximum initial allocation and `draft -> active` transition under narrow `ims_runtime` column grants and triggers. IMS-021 adds `IStockWriter.StageIssue` (`POST /api/v1/stock/issues`) staging combined physical issue movements and `consumed` reservation events atomically (advancing both `physical_version` and `version` once per affected material while keeping `StagePhysical` rejecting job-bearing lock plans). [Job drafts ADR](../adr/019-job-draft-revisions.md) · [Reservations ADR](../adr/020-stock-reservations-and-activation-gate.md) · [Stock issues ADR](../adr/021-source-aware-stock-issues.md) · [Confirmed activation ADR](../adr/022-confirmed-job-activation-and-sign-off.md)

IMS-022 uses the same executor and canonical job and position locks for `IStockWriter.StageReturn`. Original issues and committed dispositions are read under those parent locks. One operation stages the positive physical movements, immutable dispositions, and audit and receipt outcome. PostgreSQL applies one physical and projection revision per affected material and reconciles the aggregate without a reservation adjustment. [Reusable returns ADR](../adr/023-reusable-returns-and-issue-dispositions.md)

IMS-015 uses the same executor for manual opening drafts, submission and independent decision. It locks positions, materials and units before opening batch records. Approval commits establishment evidence, applicable physical movements, projection revisions, audit and receipt in one transaction. [Manual opening ADR](../adr/016-manual-opening-establishment.md)

Enforce H >= R >= 0 at commit; use DB check/unique/foreign key constraints where local rows permit, and application/domain rules under locks for cross-row invariants. For reserved issue H and R decrease together; ordinary issue only H decreases. For a return, increase H once; for post-issue waste, record disposition without another physical deduction. Returns plus post-issue waste cannot exceed the effective original issue. Mixed lines commit all or none. Closing/cancelling a job releases remaining reservations atomically; no automatic returns. Corrections preserve history and must not invalidate dependent transactions. Never repair projection discrepancies by silently rewriting balances; investigate, reconcile/rebuild controlled projections from records, and use approved business correction for real discrepancies.

### 7.3 Idempotency and failure semantics

Each posting/approval/multi-line command receives a client-generated unpredictable operation identifier. Scope the durable unique key to actor and operation ID; store action, canonical validated payload fingerprint and committed response/record references in the same transaction as the posting. Define canonicalization and retention in API/database design. On duplicate, current authorization and visibility checks still apply; if payload/action match, return the stored committed outcome without writing again; reject conflicting reuse. A unique conflict caused by concurrent duplicate submissions must be resolved after rollback or by a conflict-safe insert/read protocol, not by continuing a failed transaction. Do not persist an independently committed success record before business posting. Failed validation does not create a successful outcome. Retain the operation key for the lifetime of the associated posting or an explicitly agreed safe replay period; never silently accept a repeat after cleanup.

A timed-out connection may have committed. Client retains the original ID and payload until outcome is known, including recovery across a page reload without persisting sensitive business data in local storage; use session-scoped recovery metadata or an authorized operation-status lookup. Re-send unchanged payload with same ID only when available; otherwise query operation status or review history before creating a new posting. Do not automatically retry arbitrary POST requests with a fresh ID. Retry transient serialization/deadlock conflicts only by restarting the whole idempotent transaction with bounded backoff and fresh validation; do not retry business conflicts, insufficient stock or stale count approval automatically.

### 7.4 Counts, approval and audit

Record expected H, count time and the physical ledger version, including changes from offsetting movements. On independent Director approval of opening or count adjustment, recheck the persisted requester, current evidence, request status and reservations under lock. Controlled write-off, post-issue waste and job exceptions need approved Q-06 authority and explicit bound evidence. Keep unapproved paths disabled. Record business audit with business writes. Security denial and system diagnostics may be recorded separately.

Use separate effective business date, actual recording, approval and commit timestamps. Record physical occurrence evidence under the reviewed Q-12 policy. Current-day validation stays in place until delayed-entry controls are implemented. Rerun live stock and grant checks at actual commit. Historical reports identify effective cutoff and recorded boundary in a consistent snapshot with matched H/R streams. If R history is unavailable, report only reconstructable H for that period. Wastage and shortages remain explicit.

## 8. Authentication, authorization and security

### 8.1 Session design

IMS-007 implements ASP.NET Core Identity credential handling and same-origin cookie authentication for named staff. The cookie contains a protected opaque reference. PostgreSQL stores the reference hash, expiry and revocation state. Validate the session and account state on each protected request. Use Secure, HttpOnly, SameSite=Lax cookies in production. Validate antiforgery tokens for unsafe credentials operations and refresh them after identity transitions. Development uses the Vite or local Compose proxy. Production uses HTTPS with protected persisted Data Protection keys and explicitly trusted forwarding. Recovery and deployment operations need company review. [ADR-010](../adr/010-staff-authentication.md)

Load current account status, session validity and effective role grants from authoritative state on each protected request, not only cookie role claims. Use fixed permission identifiers in the roles document. Application handlers enforce permissions independently of UI route visibility; query filters and response DTOs enforce data scope. System Administrator has no business permission by default. Never trust actor or approver IDs in client payload. Require independent requester/approver identity even with combined roles. Block self-grant of privileged roles and last-admin removal. Apply rate limiting to sign-in/recovery; return safe errors. Record authentication/security events without credentials, cookies or reset tokens.

**Concurrent authorization policy.** Read authorization uses one current database snapshot. Protected mutations lock the actor account and recheck the session and grants in the mutation transaction before business locks. Role and status changes serialize against that same lock, update the account version and revoke sessions with the audit record. The transaction that holds the account lock first establishes the order. IMS-008 tests both concurrent administration and an admitted request revalidated after access changes. [ADR-011](../adr/011-authorization-foundation.md)

### 8.2 Operational security controls

- Deny by default; distinguish 401 and 403 and hide resource existence when scoped access requires it. Reject unauthorized lines atomically. No broad administrative bypass of stock invariants.
- Validate API input, content type, length, quantity precision and entity references. Use parameterized queries/EF Core; avoid raw interpolated SQL. Limit bulk input size and row counts. Preview/validate untrusted CSV, disallow formula evaluation, neutralize spreadsheet formula injection on export. No direct upload to a publicly served path.
- Configure restrictive security headers, content security policy compatible with SPA, no sensitive response caching, no verbose production exception details, and request limits. Use separate configuration/secrets per environment.
- Scope business/security audit independently. Q-03 and Q-09 disagree on Factory Manager business audit. Propose Management-only business retrieval and designated-admin security retrieval until resolved. Keep audit storage immutable to routine runtime operations.
- No real company data, secrets, raw interview transcripts or unapproved assets in repository, demo seed or logs. Synthetic development fixtures only. Retention/privacy and hosting obligations require company approval.

## 9. API and frontend design conventions

### 9.1 REST contract

Define versioned routes (proposed `/api/v1`) and typed requests/responses in `api-design.md`. Use explicit commands for posting, reserving, releasing, closing, approval and correction rather than general CRUD on ledger or balance rows. Catalogue/admin updates may use ordinary resource endpoints with optimistic version checks. Derive the operation actor from server context. Use OpenAPI-generated TypeScript contracts and stable machine-readable domain error codes.

| HTTP result | Intended meaning |
|---|---|
| 200 / 201 | Successful committed response; replay returns the documented original outcome |
| 400 | Malformed request or invalid binding |
| 401 / 403 | Missing authentication / authenticated but not permitted |
| 404 | Missing resource or resource outside visibility |
| 409 | Stale state, insufficient stock, conflicting operation ID or incompatible state transition |
| 422 | Well-formed input violates field/domain validation (e.g. invalid unit precision) |
| 429 | Rate limit; obey retry guidance where appropriate |
| 500 / 503 | Sanitized unexpected/unavailable service; outcome may need recovery |

Use consistent Problem Details responses containing safe title/detail, status, stable error code, correlation ID and field/line errors where applicable. Do not expose data from inaccessible resources. Paginate and filter list/history queries, bound page sizes and use deterministic sorting. Stock-changing responses include committed record references and balances. Historical replay results are not a guarantee that balances remain current; refresh query state after replay. No endpoint contract is finalized here.

### 9.2 Frontend structure and behavior

Use feature-oriented components, hooks, route pages and typed API clients. Centralize query keys, auth capability checks and error mapping. Use one application shell with navigation based on current permissions; an unauthorized API response must be handled even if the route was visible. Use TanStack Query for server state; local component/form state for draft input. Invalidate and refetch affected stock, job readiness, reports and dashboard queries after successful mutation; do not optimistically adjust stock. Disable duplicate clicks while posting, but rely on backend idempotency. Provide clear loading, no-data, validation, stale-state, forbidden and unknown-outcome states. Recover from a 401 by sign-in without silently repeating a mutation. Offer a refresh or modest polling for shared stock views; no WebSocket or live push requirement is established.

Design routine store forms for desktop/laptop and practical Director approval for smartphone. Show exact units, balances, role-appropriate actions and statuses in English with Colombo business dates. Clear prior user scoped data on shared workstation sign-out. Company expects 2–4 concurrent users and 15–30 daily transactions. Preserve the separate synthetic load target and test actual company devices in UAT.

## 10. Deployment and environments

The SPA resolves staff identity before rendering the authenticated shell. It checks server session state, cancels or clears identity-scoped TanStack Query entries when authority changes, and uses effective grants for internal navigation. The login and password-change pages use the project-owner Radix Lyra preset. Business, recovery and administration screens remain gated on their corresponding feature contracts. [Frontend ADR](../adr/013-staff-frontend.md)

```mermaid
flowchart LR
    Dev[Developer workstation] -->|PR| CI[GitHub Actions checks]
    CI -->|Versioned build artifacts| Registry[Artifact / image registry]
    Registry -->|Authorized release| Demo[Demo / staging]
    Registry -->|Separate approved release| Prod[Production HTTPS host]
    Demo --> DemoDb[(Isolated demo DB)]
    Prod --> ProdDb[(Protected production DB)]
    ProdDb --> Backup[(Encrypted protected backups)]
```

| Environment | Configuration and data |
|---|---|
| Local | Vite dev server + API + Compose PostgreSQL; synthetic seeds, isolated secrets, documented commands |
| CI | Ephemeral PostgreSQL integration DB, no production credentials; repeatable fixtures |
| Demo/staging | Separate deployment and synthetic or expressly authorized anonymized data; verify workflows and migration/restore |
| Production | Company-approved hosting, HTTPS domain, named accounts, approved opening data, restricted database network and backup ownership |

Use company-owned and funded cloud accounts and an authorized company IMS subdomain when selected. A same-origin HTTPS host and private PostgreSQL connectivity are the proposed topology. Confirm provider, budget, data handling and support owner with Management and designated IT. Use protected persistent storage and distinct migration/runtime roles. Apply versioned migrations as a release step, verify backup and upgrade on staging, and account for data compatibility during rollback.

Use `infra/compose.yaml` for reproducible local services. Add Dockerfiles and deployment configuration only when stack setup/hosting choice is agreed. Provide `.env.example` placeholders and environment variable documentation; keep secrets out of Docker layers and version control. Run containers with least privilege where practical. Capture build commit SHA, migration version, environment, acceptance evidence and owner for each release. Production release requires explicit authorization; academic demonstration can remain staged.

## 11. Testing, observability and recovery

| Test level | Focus | Evidence |
|---|---|---|
| Domain unit | BR-01–15, quantity precision, lifecycle and disposition math, boundary values | BR-T01–18 where appropriate |
| Application unit | Authorization, command validation, orchestration with test ports | Stable FR and UC identifiers |
| PostgreSQL integration | Actual migrations, constraints, concurrent postings, duplicate ID race, count staleness, job closure vs issue, correction dependencies, all-or-nothing writes and audit | AT-01–09, WF-01–10; use real PostgreSQL rather than EF InMemory for integrity |
| Security integration | All permission keys, role/account revocation, anti-CSRF, independent approval, session invalidation, scoped read/export and admin recovery | RBAC-T01–22 plus extra security cases |
| Frontend and E2E | Form errors, unauthorized routes, lost response recovery, lookup, stock flow and approval | UC-01–14 and WF scenarios |
| Non-functional | p95 targets, restore, accessibility and browser checks | NFR-03–11, AT-10 |

SRS NFR-03 proposes p95 <= 2 seconds for routine balance/search and stock posting with 10 concurrent users, 1,000 materials and 50,000 movements in a documented synthetic test environment. This is a target, not a measured result or company workload. Use indexed queries, bounded pages and projection reads; benchmark before adding caching/replicas. Ensure multi-query reports use a consistent snapshot or clearly defined cutoff. Test same-material competing issues, reservation/closure races, return/waste/reversal races, independent concurrent approvals, stale counts and duplicate operation keys. Use controlled barriers in concurrency tests and assert final ledger, reservation, projection and audit consistency, not only HTTP status.

The foundation CI verifies pinned builds, type checking, tests, PostgreSQL migrations and the same-origin Playwright stack. It checks generated OpenAPI and TypeScript drift and exercises the typed authentication client against a disposable account. [Local verification commands](../../README.md#checks)

Use sanitized logs and operational health for failed postings, authorization anomalies, DB and backup status, and projection integrity. Automate daily PostgreSQL backups and rehearse isolated restore. Record backup age (RPO at most 24 hours), restoration start and service/verification completion (the agreed target within 4–8 business hours), recovery ownership and ledger/projection/permission checks. Keep encrypted backup rotation separate from data retention. Management and IT set final record-class retention under the company-stated approximately 5–7 year minimum. Do not enable audit, ledger or receipt pruning without a reviewed policy.

## 12. Architecture decisions, risks and implementation order

Record consequential decisions in separate `docs/adr/` files after review; the table lists candidate ADRs, not existing files or accepted decisions.

| Candidate | Proposed decision | Validation / dependency |
|---|---|---|
| [ADR-001](../adr/001-modular-monolith.md) | Modular monolith and four backend projects | Implemented in the development foundation |
| ADR-002 | Immutable ledger plus transactional balance projection | Q-01/02/05/06; domain and ERD review |
| ADR-003 | PostgreSQL transaction/locking and idempotency strategy | Concurrency integration spike; API and DB design |
| [ADR-004](../adr/004-identity-persistence.md) | Staff identity persistence and initial administrator provisioning | Persistence implemented in IMS-006. IMS-007 and IMS-008 cover sessions, antiforgery, and permissions. |
| [ADR-011](../adr/011-authorization-foundation.md) | Permission policies, projection scopes and transactional guards | Gate 1 verified. Q-03 requires reviewed Storekeeper and Supervisor grants and field scopes. |
| [ADR-005](../adr/005-same-origin-and-local-persistence.md) | Same-origin packaging and database setup | Local baseline. Confirm company-owned deployment and recovery plan under Q-11. |
| ADR-006 | Quantity transport, unit precision and time semantics | Q-01/06/12, API contract |
| ADR-007 | Opening migration, independent approval and data cutover | Q-03/07; approved sample and opening count |
| [ADR-008](../adr/008-radix-shadcn-ui.md) | Radix shadcn/ui and semantic theme | Implemented in the development foundation; company branding and accessibility acceptance follow UX-D04 |
| [ADR-009](../adr/009-neon-development.md) | Neon and PowerShell launcher for daily development | Dedicated synthetic development databases. Production hosting requires Q-11. |
| [ADR-010](../adr/010-staff-authentication.md) | Staff cookie authentication, revocable sessions and antiforgery | IMS-007 engineering baseline. Company policy and operations remain open. |

Review Q-03 role and audit scope, Q-06 exception authority, Q-08 receipt evidence policy, Q-09 outputs, Q-11 operational ownership/retention and Q-12 effective-date semantics as detailed in the [decision register](../requirements/company-validation.md) (Q-04/Q-05 policy decisions are confirmed and recorded in [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md)). Apply the appropriate gate before enabling behavior.

### 12.1 Delivery sequence

1. Preserve the verified Gate 1 baseline. Scope the Storekeeper/Supervisor, duplicate delivery evidence and late-date changes independently.
2. IMS-019 draft jobs, IMS-020 durable reservations, confirmed Q-04/Q-05 runtime activation and IMS-021 source-aware stock issues preserve canonical locks and all-or-nothing ledger effects.
3. IMS-022 and IMS-023 support verified reusable returns, disposition history, job readiness and ordinary closure. Closure uses the shared locks and receipt executor and atomically settles remaining reservations. Connect the job and stock screens in IMS-024/025. IMS-026 records implemented and blocked scenarios in Gate 2 evidence. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)
4. Add controls, scoped reports/audit and agreed exports/print. Verify on staging and rehearse company-owned backups and restoration.
5. Exercise company UAT, mobile Director and shared workstation flows, signed opening preparation, training and handover. Collect company authorization before live operation.

### 12.2 Engineering definition of done

A change has stable requirement/use-case links, reviewed code, relevant automated tests, documented API/schema/ADR changes, actual check results, and no unapproved real data. A stock-affecting change must demonstrate atomicity, permission enforcement and reconciled committed state. A release additionally needs company-approved scope, UAT, reconciled opening quantities, backup restoration evidence, role review, training, support ownership and release authorization (SRS section 10).

## 13. Document relationships and traceability

| Source | Authority |
|---|---|
| [SRS](../requirements/SRS.md) | Functional and non-functional requirements, AT acceptance criteria and open Q decisions |
| [Business rules](../requirements/business-rules.md) | BR-01–15, H/R/A, disposition, lifecycle, count and transaction semantics |
| [Roles and permissions](../requirements/roles-and-permissions.md) | Permission identifiers, role bundles, approval constraints and RBAC acceptance tests |
| [Use cases](../requirements/use-cases.md) | UC-01–14 and WF-01–10, user interaction/exception semantics |
| [Repository AGENTS.md](../../AGENTS.md) | Working agreements, repository boundaries and security practices |
| `domain-model.md`, `database-design.md`, `api-design.md` (planned) | Detailed entities/invariants, physical schema and API contracts derived from this proposal |
| `docs/adr/` (planned decisions) | Accepted and superseded decisions with rationale and consequences |

The initial architecture drew on previous project drafts. IMS-001 examines the company responses, current repository and exact Gate 1 evidence. See the [impact matrix](../requirements/company-validation.md#gate-1-implementation-impact).

## Revision history

| Version | Date | Description | Status |
|---|---|---|---|
| 0.1.0 | 2026-11-30 | Initial architecture, stack, consistency, security, deployment and verification plan | Team review required |
| 0.2.0 | 2026-12-06 | Reconciled Gate 1 evidence, Gate 2 transaction readiness and production requirements. |
