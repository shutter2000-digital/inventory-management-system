# AGENTS.md — Inventory Management System

## Project context and scope

This is the internal Inventory Management System (IMS) for Shutter 2000 Plus (Pvt) Ltd, part of the IS3200 goD-P project. Management supports inventory digitalization; the detailed engineering rules remain a proposed baseline pending team and company validation. The repository contains the React SPA and ASP.NET Core API in a single product repository. The website and CRM toolkit are independent deliverables. Do not introduce a shared database or cross-repository integration without a reviewed decision.

The planned MVP includes catalogue, suppliers, opening stock, receipts, issues, returns, waste, stock lookup and movement history, jobs and reservations, counts, independent approvals, supported corrections and exceptional job decisions, reporting, audit, named user administration and recovery. Manual opening entry is mandatory; bulk CSV import, CSV report export and trends are should-have items after the core gate. Advanced costing, procurement/ERP, payment processing, serial tracking, offline posting and mobile-specific workflows are deferred unless scope is formally revised. Reservations are in the proposed MVP, not a claim that the company already uses them.

## Read before changing code

Read `README.md`, this file, the assigned issue and its dependencies, applicable ADRs, existing code/tests and the relevant specifications. Use the following as the design baseline, not evidence of completed implementation:

| Document | Repository path |
| --- | --- |
| SRS | `docs/requirements/SRS.md` |
| Business rules | `docs/requirements/business-rules.md` |
| Authorization | `docs/requirements/roles-and-permissions.md` |
| Use cases | `docs/requirements/use-cases.md` |
| Architecture | `docs/architecture/system-architecture.md` |
| Domain model | `docs/architecture/domain-model.md` |
| Database | `docs/architecture/database-design.md` |
| API | `docs/architecture/api-design.md` |
| UI/UX | `docs/design/ui-ux-design.md` |
| Backlog | `docs/planning/development-backlog.md` |

The backlog defines stable `IMS-NNN` planning IDs, dependencies and acceptance criteria. They are not GitHub issue numbers. Follow the issue and relevant specification IDs; do not assume all proposed decisions are approved. If sources conflict, identify the conflict, preserve safe behavior and obtain team review rather than silently picking a new business rule. Record consequential decisions under `docs/adr/`; update affected specifications, contracts, migrations and tests in the same reviewed change. Do not implement an unresolved exception by bypassing its guard. See IMS-001 and IMS-028 for decision gates, and API-D06/D09 for outstanding contract gaps.

## Working agreement

- Keep changes focused on the assigned issue and acceptance criteria. Check existing implementations before adding new code. Avoid speculative abstractions, unrelated refactors and unreviewed dependencies.
- Use descriptive branches such as `feat/ims-016-stock-receipts`, small commits and reviewed PRs. Link the actual GitHub issue in the PR and retain the planning ID. Do not directly push protected branches, deploy, publish, change repository settings or modify production without authorization.
- Keep one primary owner per issue; coordinate shared contracts, migrations and components with their reviewers. Do not overwrite unrelated changes. Update issue status on the shared project board, not a duplicate Markdown status list.
- Use synthetic fixtures and placeholders in `.env.example`; never commit passwords, tokens, production configuration, real customer/supplier records, raw interviews or confidential material. Public repository visibility is not permission to publish company data or assets. Company adoption and public portfolio use require approval.
- Maintain explicit scope gates: use synthetic single-location data and proposed precision/approval defaults until validated; do not freeze affected production schema or use live data without company validation and operational acceptance.

## Stack and architecture

- Backend: C# / ASP.NET Core .NET 10, EF Core with Npgsql, PostgreSQL, ASP.NET Core Identity, OpenAPI. Keep one deployable modular monolith, not microservices.
- Frontend: React, TypeScript strict, Vite, **shadcn/ui**, Tailwind CSS, Lucide, React Router, TanStack Query, TanStack Table, React Hook Form, Zod, Sonner and generated TypeScript API contracts.
- Tooling: pnpm with committed lockfile, Docker Compose, GitHub Actions, xUnit, Testcontainers (real PostgreSQL), Vitest, React Testing Library and Playwright. Pin compatible SDK/package/tool versions and document the actual commands. Do not introduce floating production dependencies or competing component libraries.
- Keep backend projects under `backend/src/Inventory.{Api,Application,Domain,Infrastructure}`; tests under `backend/tests/`. Domain has no dependency on EF Core, ASP.NET Core or database details. Application depends on Domain; Infrastructure implements Application ports and may depend on Domain; Api composes Application and Infrastructure. No cycles. Group by business capability within each layer. Avoid unnecessary generic repositories, mediators or infrastructure layers.
- Use one PostgreSQL database with `ims`, `identity`, `control` schemas. Keep EF Core mappings in Infrastructure, migrations reviewed and separate migration/runtime credentials. Never use production DBs for tests. No direct frontend DB access.
- Prefer Host + Neon for daily development on a dedicated development branch. Keep Local and Docker modes available and CI on disposable PostgreSQL. Run migrations explicitly and use the separate operator command for initial administrator provisioning. See `infra/README.md` and `backend/README.md`.
- Target `dev` for feature pull requests. Verify the pushed commit with the IMS workflow and keep review requirements in force.
- Production uses one HTTPS origin (SPA and `/api/v1`), private database access, protected persistent Data Protection keys and company-approved hosting. Use Vite proxy in development; avoid broad production CORS. Hosting and backup ownership remain open decisions.

## Inventory invariants and transaction protocol

- Physical movements are append-only; reservation events are distinct from physical movements. The balance projection is transactionally maintained and never independently editable. At commit enforce `on_hand >= reserved >= 0` and `available = on_hand - reserved`.
- Create a pending-opening position with each material. One independently approved opening establishment per material, including explicit zero. Pending is not verified zero. Block ordinary postings before opening; do not fabricate historical movements.
- Exact C# `decimal`, PostgreSQL `numeric`, API decimal strings; validate allowed unit precision and range before persistence, never silently round or use JavaScript binary floating-point for inventory decisions. Keep base units stable after history exists. Do not sum unlike units.
- Reservations reduce available only. Reserved issues reduce both physical stock and the job's own reservation; unreserved issues consume available only. Returns link to the original issue and restore stock once, not a reservation. Post-issue waste records disposition without a second stock deduction. Cumulative returns plus post-issue waste cannot exceed effective original issue. In-stock damage is a separate physical movement. Show waste and readiness exceptions explicitly.
- Draft/Active/Completed/Cancelled job lifecycle; only active jobs reserve or receive new issues. Completion/cancellation releases outstanding reservations atomically, never automatically returns issued materials. Preserve historical links. Do not equate material coverage to installation readiness. Unsupported exceptional closure/reduction and correction combinations fail closed until IMS-028 contract is reviewed.
- Posted history is immutable; corrections are independently approved compensating records, with original links and dependency checks. Count captures physical version when observed; reject stale approval even if offsetting movements leave the same quantity. No stock movement when recording a count/request; approval rechecks constraints and posts atomically. Never permit self-approval, even with multiple roles.
- All effects (ledger, reservation/disposition, balance, relevant revisions, audit, durable operation receipt) commit together. Multi-line commands are all-or-none. Read Committed + explicit locks per reviewed database protocol: determine complete affected set; lock jobs then material positions in stable ID order, then dependent records; coordinate catalogue and approval writes; re-read and validate under lock. Abort and retry whole transaction if affected set changes. Bounded whole-transaction retry for transient database contention only, not business conflicts. Enforce local constraints in DB and cross-row invariants under locks.
- Use durable actor-scoped UUID `Idempotency-Key` for non-credential business/admin mutations. Canonical versioned fingerprint and unique `(actor_id, client_operation_id)`; same key/same payload replays authorized original committed response; changed payload conflicts. Save receipt in transaction; check current authorization before replay/status lookup. Handle uniqueness races without continuing a failed transaction. Retain keys per approved policy. Never retry with a fresh key just because a response was lost.
- Store actual server UTC timestamps and separate Colombo business effective dates; routine posting is current-day only in the proposed MVP. Historical availability requires reconstructable reservation history. Low-stock threshold applies to initialized available quantity. Keep pending opening separate in reports.

## API, identity and authorization

- Follow `/api/v1`, reviewed DTOs, camelCase JSON, decimal strings, string revisions, explicit commands, bounded pagination and stable Problem Details codes. Validate input on server, reject caller-supplied actor/approval/balance claims; no direct EF entity serialization. Maintain reviewed OpenAPI and generated TypeScript client; no conflicting hand-written contracts. Use explicit expected versions for guarded edits and count physical versions as specified.
- Identity: named staff accounts, no public registration. Secure HttpOnly SameSite=Lax cookies in production, server-validated sessions and antiforgery on unsafe requests including login/logout/recovery as applicable. No JWT or credentials in localStorage. Use current account status and effective grants on protected requests; enforce revocation on permission/password/status changes and recheck in-flight mutations as specified. Rate-limit login/recovery, avoid account enumeration and return JSON 401/403 rather than redirects. Use one-time approved recovery, no fixed bootstrap passwords, no secrets in logs.
- Follow `docs/adr/010-staff-authentication.md` for sessions and the password-change restriction. Require authentication explicitly for protected routes. Preserve current-account validation and the account-before-session locking protocol. Recovery completion awaits an approved token contract. Keep effective business permissions empty until IMS-008 supplies the mapping.
- Five proposed permission bundles (Management Approver, Factory Manager, Staff Viewer, Operational Viewer, System Administrator). Use exact permission identifiers from roles specification; deny by default; authorize routes, handlers, resources, fields and exports. System Administrator has no stock access by default. No self-grant or last-admin removal. Independent reviewers must be different people. Restricted viewers receive scoped DTOs, not full data hidden in UI. Separate business/security audits with redacted details.

## Frontend and shadcn/ui conventions

- Standard component library is shadcn/ui. Commit component source under `frontend/src/components/ui/`; shared app components under `components/shared/` and reusable inventory components under `components/inventory/`. Feature-specific pages, queries, forms and tests live under `src/features/`. Keep router/providers/layouts in `src/app/` and shared API/auth/query/quantity/date utilities in `src/lib/`.
- Use the Radix Nova preset in `frontend/components.json` and the pinned shadcn CLI in the frontend manifest. Commit generated source, theme variables and lockfile changes. Use the `@/` alias and the light, desktop-first semantic Tailwind theme. Company branding remains open.
- Use one permission-driven sidebar and shell, accessible semantic controls and keyboard navigation, consistent tables with server filtering/pagination, and explicit labels/units/statuses. Dedicated pages for complex multi-line postings; use Dialog/Sheet for small forms, AlertDialog for consequential confirmations, Sonner only as supplementary feedback. Persistent inline errors, stale-state warnings, loading/empty/forbidden states and unknown-outcome recovery are required. Do not expose unsupported actions or mock a review bypass.
- Use TanStack Query for server state; draft form state stays local. Generated client centralizes cookies, CSRF, Problem Details and stable error codes. Query keys scoped to current identity; clear/cancel sensitive cache on logout or permission change. Never fetch forbidden fields then hide with CSS. Refetch balances, job readiness and affected reports after committed writes; no optimistic stock mutations or offline posting. Retain exact operation key/payload in memory until outcome known; only safe session-scoped recovery metadata may persist. Use `/operations/{clientOperationId}` and same-key unchanged retry when permitted; a missing status is not proof of failure. Do not auto-replay credential actions or retry under another user.

## Tests and development commands

Run these commands from the IMS repository root. The setup guides in `README.md`, `backend/README.md`, `frontend/README.md` and `infra/README.md` document exact tool versions, local configuration, explicit migrations and the isolated Playwright smoke test.

```bash
# Backend (integration tests require Docker in Linux container mode)
dotnet restore backend/Inventory.slnx --locked-mode
dotnet build backend/Inventory.slnx --no-restore
dotnet test backend/Inventory.slnx --no-build
# Frontend
pnpm --dir frontend install --frozen-lockfile
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
# Local PostgreSQL (after setting up .env)
docker compose --env-file .env -f infra/compose.yaml up -d --wait postgres
```

- Use domain unit tests and real PostgreSQL Testcontainers integration tests for migrations, constraints, atomic rollback, lock ordering, concurrency, replay, count staleness and disposition capacity. SQLite/in-memory DB is not proof of PostgreSQL correctness.
- Test permission denial, restricted response fields, CSRF, revocation, separate approvers and safe recovery. Every stock-affecting feature tests normal, invalid and concurrent paths as applicable, exact precision and audit effects. Use React Testing Library/Vitest for component behavior and Playwright for full-stack workflows with synthetic roles and data.
- Foundation CI verifies build, lint/typecheck, tests, migrations and a full-stack smoke test. IMS-009 will add the generated client and OpenAPI drift checks. Record exact commands, outcomes and not-run checks. Do not label UAT, performance or restore evidence successful without execution. Protect logs and personal data. Company sign-off and verified opening are required before live use.

## Delivery and definition of done

Start with IMS-001/002/004, then IMS-003/005. Deliver the first real vertical slice (login → material → independent opening → receipt → balance/history/audit) at IMS-018 before expanding inventory complexity. Follow dependencies in the backlog; gates IMS-026, IMS-038 and IMS-045 cover fulfillment, mandatory verification and release. Optional work follows the mandatory gate. No production deployment or MVP-ready claim while mandatory safety/acceptance paths remain unresolved.

An issue is done only when acceptance criteria are met, relevant tests are executed and evidence recorded, CI passes, docs/contracts/ADRs/migrations updated as applicable, no secrets or real records are exposed, and a human reviewer accepts the change. Include actual commands/results, unresolved decisions and limitations in the PR. A mock, merge, or successful HTTP response alone is not proof of inventory correctness or company acceptance.
