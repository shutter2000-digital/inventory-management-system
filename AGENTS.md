# AGENTS.md — Inventory Management System

## Project context and scope

This is the internal Inventory Management System for Shutter 2000 Plus (Pvt) Ltd and the IS3200 goD-P project. The React SPA and ASP.NET Core API share this repository. Website and CRM are separate workstreams. See the [IMS-001 company decision register](docs/requirements/company-validation.md) for confirmed scope, proposals and approval gates.

The MVP includes one usable-stock position per material, catalogue and suppliers, verified manual opening, receipts, issues, returns, approved waste and adjustments, jobs and immediate reservations, reporting/audit and named account administration. Use responsive English web workflows, including Director approval on mobile. Optional bulk import prepares drafts. CSV/PDF, printable outputs and historical views follow Q-09c priorities. Costs, procurement, payment, CRM, serial/lot, warehouse/bin, offline and native app changes remain excluded.

## Read before changing code

Read `README.md`, this file, the assigned issue and its dependencies, applicable ADRs, existing code/tests and the relevant specifications. Use the following as the design baseline, not evidence of completed implementation:

| Document | Repository path |
| --- | --- |
| SRS | `docs/requirements/SRS.md` |
| Company decisions and Gate 2 readiness | `docs/requirements/company-validation.md` |
| Business rules | `docs/requirements/business-rules.md` |
| Authorization | `docs/requirements/roles-and-permissions.md` |
| Use cases | `docs/requirements/use-cases.md` |
| Architecture | `docs/architecture/system-architecture.md` |
| Domain model | `docs/architecture/domain-model.md` |
| Database | `docs/architecture/database-design.md` |
| API | `docs/architecture/api-design.md` |
| UI/UX | `docs/design/ui-ux-design.md` |
| Backlog | `docs/planning/development-backlog.md` |

Use stable IMS planning, requirement and acceptance IDs. Read the company register and current contract before lifecycle, role, receipt evidence or dating changes. Keep unresolved authority fail-closed. Record consequential decisions in reviewed specs and ADRs and update affected contract, migrations and tests with the implementation.

## Working agreement

- Keep changes focused on the assigned issue and acceptance criteria. Check existing implementations before adding new code. Avoid speculative abstractions, unrelated refactors and unreviewed dependencies.
- Use descriptive branches such as `feat/ims-016-stock-receipts`, small commits and reviewed PRs. Link the actual GitHub issue in the PR and retain the planning ID. Do not directly push protected branches, deploy, publish, change repository settings or modify production without authorization.
- Keep one primary owner per issue; coordinate shared contracts, migrations and components with their reviewers. Do not overwrite unrelated changes. Update issue status on the shared project board, not a duplicate Markdown status list.
- Use synthetic fixtures and placeholders in `.env.example`; never commit passwords, tokens, production configuration, real customer/supplier records, raw interviews or confidential material. Public repository visibility is not permission to publish company data or assets. Company adoption and public portfolio use require approval.
- Use synthetic single-location data and the approved company catalogue profile where relevant. Generic scale remains six places. Use current-day date validation and configured independent approvals until policy and implementation are reviewed. Company UAT and live authorization gate production use.

## Stack and architecture

- Backend: C# / ASP.NET Core .NET 10, EF Core with Npgsql, PostgreSQL, ASP.NET Core Identity, OpenAPI. Keep one deployable modular monolith, not microservices.
- Frontend: React, TypeScript strict, Vite, **shadcn/ui**, Tailwind CSS, Lucide, React Router, TanStack Query, TanStack Table, React Hook Form, Zod, Sonner and generated TypeScript API contracts.
- Tooling: pnpm with committed lockfile, Docker Compose, GitHub Actions, xUnit, Testcontainers (real PostgreSQL), Vitest, React Testing Library and Playwright. Pin compatible SDK/package/tool versions and document the actual commands. Do not introduce floating production dependencies or competing component libraries.
- Keep backend projects under `backend/src/Inventory.{Api,Application,Domain,Infrastructure}`; tests under `backend/tests/`. Domain has no dependency on EF Core, ASP.NET Core or database details. Application depends on Domain; Infrastructure implements Application ports and may depend on Domain; Api composes Application and Infrastructure. No cycles. Group by business capability within each layer. Avoid unnecessary generic repositories, mediators or infrastructure layers.
- Use one PostgreSQL database with `ims`, `identity`, `control` schemas. Keep EF Core mappings in Infrastructure, migrations reviewed and separate migration/runtime credentials. Never use production DBs for tests. No direct frontend DB access.
- Prefer Host + Neon for daily development on a dedicated development branch. Keep Local and Docker modes available and CI on disposable PostgreSQL. Run migrations explicitly and use the separate operator command for initial administrator provisioning. See `infra/README.md` and `backend/README.md`.
- Target `dev` for feature pull requests. Verify the pushed commit with the IMS workflow and keep review requirements in force.
- Plan company-owned cloud and a dedicated IMS subdomain, with one HTTPS origin, private database, protected Data Protection keys and named maintenance/support. Automate daily PostgreSQL backup and rehearse RPO ≤24 hours and the agreed 4–8 business-hour restore target. Agree retention by record class and keep it separate from backup rotation.

## Inventory invariants and transaction protocol

- Physical movements are append-only; reservation events are distinct from physical movements. The balance projection is transactionally maintained and never independently editable. At commit enforce `on_hand >= reserved >= 0` and `available = on_hand - reserved`.
- Create a pending-opening position with each material. One independently approved opening establishment per material, including explicit zero. Pending is not verified zero. Block ordinary postings before opening; do not fabricate historical movements.
- Manual opening locks the complete material set before the batch and line rows. Keep the preparer fixed, record independent sign-off, and commit evidence with the projection, audit and receipt. Zero opening advances the projection revision without a physical movement. [Manual opening ADR](docs/adr/016-manual-opening-establishment.md)
- Exact C# `decimal`, PostgreSQL `numeric`, API decimal strings; validate allowed unit precision and range before persistence, never silently round or use JavaScript binary floating-point for inventory decisions. Keep base units stable after history exists. Do not sum unlike units.
- Reservations reduce available only. A reserved issue consumes stock and its own reservation, and unreserved issue consumes available stock. Reusable returns link to original issues and restore general stock once. Bound cumulative returns plus post-issue waste by effective original issue. Post-issue waste has no additional physical deduction. In-stock damage needs controlled Director-approved write-off. Keep unsupported approval and replacement paths disabled.
- Preserve unique external job references, original signed-off BOM, attributable revisions and separately authorized replacement/overrun. IMS-019 implements Draft persistence, snapshots and real job locks. IMS-020 adds durable reservations, immutable allocation/release events, trigger-guarded `reserved` projection updates, explicit release, atomic two-job reallocation and read-only draft allocation previews. Confirmed Q-04/Q-05 policy (`Q04-D1`–`D4`, `Q05-D1`–`D6`) enables public runtime activation (`POST /api/v1/jobs/{id}/activate`) with authenticated digital BOM sign-off (self-prepared FM approval permitted; optional external `signOffReference`), automatic maximum initial allocation (`min(required, available)`), and narrow trigger-guarded `ims_runtime` column grants. IMS-021 adds source-aware physical stock issues (`POST /api/v1/stock/issues` via `IStockWriter.StageIssue`), immutable `consumed` reservation events, authoritative `effectiveNetIssued`, and `jobs.read`-scoped movement filtering, redaction, replay and recovery. Complete/cancel (IMS-023) atomically releases unused reservations (`Q05-D6`) under FM digital handover authorization (`Q04-D4`) and keeps issued stock attributable to explicit returns/disposition. [Job draft ADR](docs/adr/019-job-draft-revisions.md) · [Reservation ADR](docs/adr/020-stock-reservations-and-activation-gate.md) · [Stock issues ADR](docs/adr/021-source-aware-stock-issues.md) · [Confirmed activation ADR](docs/adr/022-confirmed-job-activation-and-sign-off.md)
- Posted history is immutable; corrections are independently approved compensating records, with original links and dependency checks. Count captures physical version when observed; reject stale approval even if offsetting movements leave the same quantity. No stock movement when recording a count/request; approval rechecks constraints and posts atomically. Never permit self-approval, even with multiple roles.
- All effects (ledger, reservation/disposition, balance, relevant revisions, audit, durable operation receipt) commit together. Multi-line commands are all-or-none. Read Committed + explicit locks per reviewed database protocol: determine complete affected set; lock jobs then material positions in stable ID order, then dependent records; coordinate catalogue and approval writes; re-read and validate under lock. Abort and retry whole transaction if affected set changes. Bounded whole-transaction retry for transient database contention only, not business conflicts. Enforce local constraints in DB and cross-row invariants under locks.
- Use durable actor-scoped UUID `Idempotency-Key` for non-credential business/admin mutations. Canonical versioned fingerprint and unique `(actor_id, client_operation_id)`; same key/same payload replays authorized original committed response; changed payload conflicts. Save receipt in transaction; check current authorization before replay/status lookup. Handle uniqueness races without continuing a failed transaction. Retain keys per approved policy. Never retry with a fresh key just because a response was lost.
- Catalogue commands share the existing account lock before claiming the receipt and locking positions. Use the existing transaction service for the IMS-014 extension. Coordinate new stock or demand tables with catalogue archive and unit-history guards before allowing writes that depend on them. [Catalogue transactions](docs/adr/014-catalogue-transactions.md)
- Keep supplier details within authorized projections. Preserve current material-to-supplier lock ordering for archive/receipt coordination. Q-08 duplicate delivery evidence is a new-request policy independent of actor-scoped replay. Implement only reviewed normalization and scope, and reconcile legacy records before applying a database rule.
- Use the shared executor and lock plan for inventory commands. Register the action and recovery scope together, stage effects in one transaction and verify the matching ledger, projection, audit and receipt. Extend job and reservation locks/grants with their persistence so recovery and stock writes stay fail-closed. [Stock transaction kernel](docs/adr/015-stock-transaction-kernel.md)
- Keep physical occurrence evidence, effective Colombo date, recorded UTC, approval and commit times distinct. Current-day new postings remain enforced until reviewed Q-12 behavior ships. Late entry must recheck live authorization/opening/capacity and preserve original lawful replay. Use matched H/R effective-date and recorded cutoffs for historical availability. Low stock compares initialized available to an optional configured threshold.

## API, identity and authorization

- Follow `/api/v1`, reviewed DTOs, camelCase JSON, decimal strings, string revisions, explicit commands, bounded pagination and stable Problem Details codes. Validate writable DTOs and derive actor and approval identity on the server. Attach stable operation names and response metadata. Commit API changes, `docs/architecture/openapi.json` and `frontend/src/lib/api/generated/` together. [Contract ADR](docs/adr/012-api-contract-generation.md)
- Identity: named staff accounts, no public registration. Secure HttpOnly SameSite=Lax cookies in production, server-validated sessions and antiforgery on unsafe requests including login/logout/recovery as applicable. No JWT or credentials in localStorage. Use current account status and effective grants on protected requests; enforce revocation on permission/password/status changes and recheck in-flight mutations as specified. Rate-limit login/recovery, avoid account enumeration and return JSON 401/403 rather than redirects. Use one-time approved recovery, no fixed bootstrap passwords, no secrets in logs.
- Follow `docs/adr/010-staff-authentication.md` and `docs/adr/011-authorization-foundation.md`. Protect business endpoints with `RequirePermissions`, `RequireAnyPermission` or a named permission policy. Keep the fail-closed defaults and shared CSRF middleware. Use `StaffAuthorization` in handlers and revalidate inside the mutation transaction before business locks. Recovery completion awaits an approved token contract.
- Preserve the five Gate 1 bundles and exact test matrix until a reviewed role change updates seeds, projections and client enforcement together. Use narrowly scoped Storekeeper operations and Supervisor allocation/availability. System Administrator has no default business grant. Keep business audit Management-only under the interim proposal pending Q-03/Q-09. Use the persisted requester/preparer for each independent decision.

## Frontend and shadcn/ui conventions

- Standard component library is shadcn/ui. Commit component source under `frontend/src/components/ui/`; shared app components under `components/shared/` and reusable inventory components under `components/inventory/`. Feature-specific pages, queries, forms and tests live under `src/features/`. Keep router/providers/layouts in `src/app/` and shared API/auth/query/quantity/date utilities in `src/lib/`.
- Use the project-owner `b7C9wSgHS` preset with Radix Lyra, Mist and local Noto Sans. Keep the pinned shadcn CLI and commit component source, theme variables and lockfile changes. Use the `@/` alias and the canonical semantic tokens. Company branding remains open. [Design system](docs/design/design-system.md)
- Use one permission-driven sidebar and shell, accessible semantic controls and keyboard navigation, consistent tables with server filtering/pagination, and explicit labels/units/statuses. Dedicated pages for complex multi-line postings; use Dialog/Sheet for small forms, AlertDialog for consequential confirmations, Sonner only as supplementary feedback. Persistent inline errors, stale-state warnings, loading/empty/forbidden states and unknown-outcome recovery are required. Do not expose unsupported actions or mock a review bypass.
- Use TanStack Query for server state and local state for forms. The shared client centralizes cookies, CSRF, Problem Details and stable error codes. Use `protectedQueryKey(session.scope, ...parts)` for protected queries and mutations, forward cancellation, declare route permissions and reuse the application shell. Render the server-authorized DTO. Refetch balances, job readiness and affected reports after committed writes. Retain the exact operation key and payload in memory until the outcome is known. Only safe session-scoped recovery metadata may persist. Use `/operations/{clientOperationId}` and same-key unchanged retry when permitted. Never auto-replay credentials or retry under another user. [New page checklist](frontend/README.md#add-a-feature-page)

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
- Foundation CI verifies builds, lint, type checking, tests, migrations, API contract drift and the disposable Playwright authentication flow. Regenerate with `node frontend/scripts/generate-api.mjs` and verify with `node frontend/scripts/generate-api.mjs --check`. Record exact outcomes and any pending checks. Protect logs and personal data. Company sign-off and verified opening are required before live use.

## Delivery and definition of done

The Gate 1 slice is verified at IMS-018. Use the [IMS-001 readiness assessment](docs/requirements/company-validation.md#gate-2-transaction-readiness) and backlog for draft, activation, compatibility and exception paths. Gates IMS-026, IMS-038 and IMS-045 require applicable fulfillment, verification and release evidence. Company UAT, approved scope, verified opening, training and restore ownership gate production.

An issue is done only when acceptance criteria are met, relevant tests are executed and evidence recorded, CI passes, docs/contracts/ADRs/migrations updated as applicable, no secrets or real records are exposed, and a human reviewer accepts the change. Include actual commands/results, unresolved decisions and limitations in the PR. A mock, merge, or successful HTTP response alone is not proof of inventory correctness or company acceptance.
