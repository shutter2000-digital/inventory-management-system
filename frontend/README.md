# IMS frontend

Use Node.js **24.23.0** and pnpm **11.9.0**. Run the commands from the IMS repository root.

```sh
pnpm --dir frontend install --frozen-lockfile
pnpm --dir frontend dev
```

Open <http://localhost:5173>. Start the API using the [backend guide](../backend/README.md). Vite proxies application API requests and liveness to <http://localhost:5080>. Set `VITE_API_PROXY_TARGET` in the Vite terminal or `frontend/.env.local` if the API uses a different local port. The built SPA requests these paths on its current origin. The [infrastructure guide](../infra/README.md) covers the optional same-origin Compose configuration.

Provision a synthetic staff administrator through the backend operator command. Open `/login`, use your assigned username, complete the first password change and sign in with your new password. Start local testing with `.\scripts\dev.ps1 -Mode Host -Database Local -Migrate`. [Bootstrap instructions](../backend/README.md#provision-the-first-administrator)

The [PowerShell launcher](../infra/README.md#launcher-modes) can run both host processes with hot reload or serve the built SPA and API through Compose. Set `IMS_FRONTEND_PORT` and `IMS_API_PORT` for launcher-managed host ports. The launcher passes the proxy target to Vite and keeps database settings in backend or operator processes.

## Source layout

| Path | Contents |
| --- | --- |
| `src/app/` | Application router, providers and shell |
| `src/components/ui/` | Committed shadcn/ui components |
| `src/components/shared/` | Shared page and state components |
| `src/components/inventory/` | Server-paged tables, filters, labelled fields, record pickers and operation feedback |
| `src/lib/api/` | Shared same-origin fetch client and generated contracts |
| `src/lib/auth/`, `src/lib/navigation/` | Session coordinator, permission predicates and route catalogue |
| `src/features/auth/` | Staff sign-in, mandatory and voluntary password changes, and account summary |
| `src/features/catalogue/` | Category and unit management, catalogue queries and shared record workflows |
| `src/features/materials/`, `src/features/suppliers/` | Lists, detail views and forms |
| `src/features/stock/` | Stock balances, code-only availability, receipt review and physical history |
| `src/features/opening/` | Opening batches, draft editing, submission and independent decisions |

Use the `@/` alias for imports from `src/`. Use the committed Radix Lyra components and Mist tokens from preset `b7C9wSgHS`. The package manifest pins direct dependencies and the lockfile records the complete install. [Design-system guide](../docs/design/design-system.md) · [ADR-013](../docs/adr/013-staff-frontend.md)

## API client

`src/lib/api/generated/` contains the generated TypeScript types and Zod validators. The application provider owns one auth client and its CSRF lifecycle. Use `useAuthSession()` for session-aware UI and the shared API client for feature requests. Pass TanStack Query's `signal` to reads. The session coordinator checks the server after an uncertain credential outcome. [Contract workflow](../backend/README.md#maintain-the-http-contract)

`ApiError` carries the HTTP status, stable code, structured problem and Retry-After information. Cancellation preserves the abort reason. Queries and mutations have automatic retries disabled. Catalogue views layer an RFC 3339 offset validator over the generated timestamp fields where the existing API emits offsets. The generated files and HTTP contract retain their existing definitions.

Use synthetic fixtures isolated in tests for planned endpoints. Validate implemented fixtures with the generated schemas and replace provisional fixtures when the actual endpoint is generated.

## Materials, categories, units and suppliers

| Route | Access and actions |
| --- | --- |
| `/app/materials` | `materials.read`. Staff Viewer, Factory Manager or Management Approver receives the standard list when granted. Operational Viewer alone receives the active code, name and unit lookup. |
| `/app/materials/:id`, `/app/materials/new`, `/app/materials/:id/edit` | Standard material access. Create, edit and archive require their respective `materials.*` action grants. |
| `/app/catalogue`, `/app/catalogue/{categories,units}/{new,:id,:id/edit}` | `catalogue.configure`. The catalogue page has Categories and Units tabs. The same grant controls configuration writes. |
| `/app/suppliers`, `/app/suppliers/:id` | `suppliers.read` for summaries. The contact and notes section also requires `suppliers.update`. |
| `/app/suppliers/new`, `/app/suppliers/:id/edit` | `suppliers.read` and `suppliers.update`. Create and archive also require their respective action grants. |

Use the route guards for direct links and action checks for controls. Effective grants govern combined roles. The default System Administrator receives only its configured grants. Record identity is the opaque UUID; stable codes remain available for search. Keep nullable contact fields and notes within the authorized projection. [Catalogue and supplier API](../docs/architecture/api-design.md#5-catalogue-suppliers-and-stock-reads)

`InventoryTable` renders controlled server paging and sorting, and `useListFilters` handles a 300 ms search debounce and safe list URL parameters. The visible search string stays in memory. Use React Hook Form, Zod, labelled shadcn fields and the generated input types. Report server field errors inline and retain the draft on a stale revision until the user reviews and reloads current values. Archive uses a reasoned confirmation and the expected record version. Historical units remain visible when editing and respect the established-opening restriction. Material quantities and thresholds use exact strings with the selected unit and material precision. Blank threshold means `null`, and zero is a deliberate configured value. Opening status comes from the API.

### Business mutations and recovery

Use `BusinessCommand` with the existing same-origin API client. Each deliberate action binds one UUID operation key to its serialized request. Keep that request in memory, bound to the verified identity and grants. The tab stores only the operation ID, action and actor ID as a recovery reminder. When a reply is uncertain, check the authorized GET `/api/v1/operations/{clientOperationId}`. A 404 leaves the result unknown. An explicit retry uses the exact request and key if the verified scope and original request are still available. After a reload, status lookup and manual review are available from the reminder. A confirmed commit refreshes affected queries and opens a current authorized record when possible. [Operation recovery contract](../docs/architecture/api-design.md#41-idempotency-contract)

## Add a feature page

1. Add the reviewed DTOs and operation bindings. Decide the server and frontend capability requirements together.
2. Register a lazy `/app/*` route under `ProtectedRoute` and wrap the feature route in `PermissionRoute`. Add the label, group, icon, permission and availability to `src/lib/navigation/registry.ts`.
3. Compose with `PageHeader`, Cards, fields, table and status primitives from the design system. Keep feature-specific fields, state and queries under its feature directory.
4. Start protected requests in the guarded feature after it receives a verified scope. React Router loaders can run before the guard renders. Use `protectedQueryKey(session.scope, "feature", ...filters)` for protected query and mutation keys. Pass the query's `signal` to reads, and supply `session.scope.signal` for operations that support cancellation. Keep sensitive caches in memory.
5. Test direct navigation, empty and unavailable states, effective permission loss, keyboard access and reflow. Use server-approved DTO projections for restricted viewers.

The entry point `/` resolves the session. `/login` is public, `/app/change-password` supports restricted and ordinary sessions, and `/app` and `/app/account` require a fully verified session. Vite development also provides authenticated `/app/system-status` and `/app/design-system`. The coordinator checks the session on entry, after sign-in, on focus at most once every 30 seconds, on cross-tab invalidation and on explicit refresh. [Session lifecycle](../docs/adr/013-staff-frontend.md)

## Opening and stock screens

| Route | Access |
| --- | --- |
| `/app/inventory/balances` | `stock.balance.read` and `materials.read`. The server’s standard scope sees the balance table. Operational Viewer scope sees active-code availability. |
| `/app/inventory/balances/:materialId` | Standard balance scope. |
| `/app/inventory/receive` | `stock.receipt.post`, standard balance scope, and standard movement scope. Linking a supplier also requires `suppliers.read`. Open it from balances or movement history. |
| `/app/inventory/movements`, `/:movementId`, and `/postings/:postingId` under the same path | Standard scope with `stock.movements.read`. Receipt source details and supplier and delivery-reference filters require `suppliers.read`. |
| `/app/opening-stock` and `/:batchId` | `opening.prepare` or `opening.approve`. |
| `/app/opening-stock/new` and `/:batchId/edit` | `opening.prepare`. The persisted preparer owns draft edits and submission. A pending decision requires `opening.approve` and a different verified actor. |

The application shell uses the full content width. Tables have named scroll areas. Receipt and opening forms use labelled lines that stack at narrow widths, plus a deliberate review and confirmation step for posting and opening decisions. Quantities remain exact strings. Pending opening displays unavailable balance quantities, approved zero displays zero, and low-stock status comes from the server. Historical views use authorized current labels and retain recorded unit identities, quantities and source references. [Design system](../docs/design/design-system.md) · [Stock reads](../docs/architecture/api-design.md#5-catalogue-suppliers-and-stock-reads)

Receipt selection uses active materials with approved opening and active suppliers. Required evidence uses `deliveryReference` and conditional `notes` for a supplier-less receipt. The review preserves each submitted line and repeated material. The server supplies the Colombo effective date. The committed result remains visible with posting and movement links and the original balance snapshot. Current balances and history refetch under the verified identity scope. [Receipt API](../docs/architecture/api-design.md#verified-receipts)

Opening forms select active materials awaiting opening and use their base units and precision. Approvers review original quantities, evidence and revision together. When a draft changes elsewhere, the editor shows current server lines alongside the retained inputs and lets the preparer explicitly adopt the current revision. A posted all-zero batch displays verified establishment without a movement or posting link. [Opening API](../docs/architecture/api-design.md#9-opening-stock-and-optional-imports-uc-12)

Stock and opening writes share the same session-bound operation store as the catalogue. The operation ID, actor ID and action persist as a tab reminder scoped to the original actor across account switches. The exact payload stays in memory for the current authenticated scope. For an uncertain outcome, check status and use the original key and payload if an identical retry is available. A 404 stays unresolved. A successful status check supplies authorized references to current records. The original committed snapshot comes from the original response or its authorized replay. Company validation of supplier-less evidence and restricted availability remains under IMS-001. [Operation recovery](../docs/architecture/api-design.md#41-idempotency-contract) · [Receipt and visibility ADR](../docs/adr/018-stock-receipt-evidence-and-visibility.md)

### IMS-018 verification handoff

Use the disposable same-origin stack and synthetic role fixture in the browser verification guide. Run `pnpm --dir tests/e2e test:auth-ui` for the existing staff and catalogue suite and the opening-to-receipt scenarios. Review the desktop, tablet and mobile evidence under `tests/e2e/test-results/ims-017-visual/` or the CI artifact with the same name. [Browser setup](../.github/workflows/README.md)

The [Gate 1 runbook](../docs/testing/gate-1.md) follows the same synthetic materials from catalogue creation through independent opening, verified receipt, restricted lookup and PostgreSQL evidence. The browser suite also exercises a stale draft, rejection, an all-zero batch and recovery after a committed response is interrupted.

## Company workflow changes

Generated contracts cover draft jobs, approval, reservations, issues, returns and disposition history. IMS-023 adds `GetJobReadiness`, `CompleteJob` and `CancelJob` for 60 OpenAPI operations in `src/lib/api/generated/`. IMS-024/025 own the job, issue, return and closure screens.

### IMS-024 and IMS-025 integration handoffs

- **Draft selection, BOM and allocation preview (IMS-024):** Show current vs. approved revisions clearly (`hasApprovedRequirements` distinguishes Draft from approved commitments; render optional `signOffReference` when present). Call `GET /api/v1/jobs/{id}/allocation-plan` (requires `jobs.read`, `stock.balance.read`, `materials.read` standard scope) to render required quantities, `availableQuantity` (`null` for pending opening), automatic maximum `proposedAllocation` (`min(required, available)`), `proposedShortage`, and `ineligibilityReason` (`material_inactive` or `opening_required`). Treat the preview as read-only — it creates no commitment.
- **Confirmed runtime activation flow (IMS-024):** Inspect `activationEnabled` (`true`), `actorCanActivate` (`false` for Staff Viewer), `planEligible` and `canActivate` (`activationEnabled && actorCanActivate && planEligible`). Present `proposedAllocation` as non-editable automatic maximum allocation (deliberate under-allocation fails with `409 job.staleAllocationPlan`). Require an explicit `AlertDialog` capturing required operational audit `reason` and optional external `signOffReference` (leave blank if absent; never fabricate placeholders). Self-prepared Factory Manager draft activation is permitted (`Q04-D2`). Retain `stockVersion` per line; on `409 job.staleAllocationPlan`, reload the preview before reconfirming with a new operation key. [Confirmed activation ADR](../docs/adr/022-confirmed-job-activation-and-sign-off.md)
- **Reservations, partial/complete release and reallocation (IMS-024):** Use exact decimal strings and string revision tokens (`expectedJobVersion`, `expectedApprovedRevision`, `expectedReservationVersion`, optional `expectedStockVersion`). Separate `ReleaseJobReservation` + `ReserveJobStock` is not atomic; present `ReallocateJobStock` (`jobs.release` + `jobs.reserve` + `jobs.read`) for atomic cross-job priority moves with explicit confirmation (`AlertDialog`) and mandatory reason.
- **Shortages and free stock (IMS-024):** Display `approvedQuantity`, real `effectiveNetIssued`, `allocatedTotal`, `releasedTotal`, `consumedTotal`, `outstandingReserved`, `unallocatedDemand` and `shortage` per approved requirement (`consumedQuantity` per reservation, `issueMovementId` on `consumed` events). Display `currentAvailable` strictly as a separate free-stock indicator only when `currentAvailableDisclosed` is `true` — never present free stock as committed to the job or sum across unlike units.
- **Source-aware stock issue screen (IMS-025):** Wire `PostStockIssue` (`POST /api/v1/stock/issues`, `201 Created`, `Location: /api/v1/stock/postings/{postingId}`) with explicit mutually exclusive line modes (`reserved`, `unreservedJob`, `unreservedNonJob`) and support mixed lines in one atomic posting. Keep `jobId` filter on movement history gated behind `jobs.read`. Handle `null`-redacted job fields and job-bearing `issueReference` cleanly when `jobs.read` is absent. Render any future printable issue slip strictly from **committed** posting/movement records, never unsubmitted form drafts. [Stock issues ADR](../docs/adr/021-source-aware-stock-issues.md)
- **Reusable returns (IMS-025).** Use `GetIssueDispositions` to show the source unit, live capacity and paged history. `PostStockReturn` accepts exact positive decimal strings against the original issue IDs with a verified reason on each ordered line. A `409 stock.dispositionCapacity` prompts a fresh read. Recover the original commit by its operation key and refetch the current balance and capacity. Job-linked return links and reasons follow live `jobs.read`. [Reusable returns ADR](../docs/adr/023-reusable-returns-and-issue-dispositions.md)
- **Readiness and closure (IMS-024/025).** Use `GetJobReadiness` to display original and current approval, effective issues, reservations, unallocated demand and remaining issue demand. Present free stock separately. Honor `canComplete`, `canCancel` and the blocker codes. Send the opaque review token with the expected job and applicable approved revision. Require explicit confirmation. On stale review, refresh before asking the actor to confirm again. Render the immutable committed closure and released reservation references, then refetch authorized readiness, reservations and stock through the existing query scopes. [Closure ADR](../docs/adr/024-job-readiness-and-normal-closure.md)
- **Committed results, replay and recovery:** Reuse the existing `BusinessCommand` session-scoped recovery store and `protectedQueryKey` (do not add a second recovery framework). Distinguish the persistent original committed result snapshot (returned on first commit and same-key replay with `Idempotency-Replayed: true`) from live state refetched under the verified identity scope; a later release or issue changes live `remainingQuantity` without altering an earlier replay response. Load per-reservation event history on demand via `ListJobReservationEvents` rather than fetching unbounded histories on detail views. [Job API](../docs/architecture/api-design.md#7-jobs-and-allocation-uc-02-uc-10-uc-11) · [ADR-020](../docs/adr/020-stock-reservations-and-activation-gate.md)

Gate 1 routes and generated clients remain the implemented contract. Before provisioning company roles, add reviewed Storekeeper receipt context and Supervisor job/availability scope with server-authorized fields. Test phone approval, named-account switching, scoped operation recovery and current permissions. Upcoming work includes immediate partial allocation, independently reviewed controls and prioritized printable or report outputs. [Company workflow decisions](../docs/requirements/company-validation.md) · [UI/UX specification](../docs/design/ui-ux-design.md)

## Verification

```sh
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
```

Vitest covers credentials, route guards, identity-scoped caches, catalogue projections, exact quantities, and mutation recovery. The disposable same-origin Playwright run exercises the real API and database with synthetic accounts and records. Open `tests/e2e/test-results/ims-013-visual/` locally or download the `ims-013-visual-review` artifact from the browser CI job. If session verification is unavailable, check that Vite can reach the API on the configured proxy target. If PowerShell blocks the pnpm script shim, run `pnpm.cmd`. [Playwright and screenshot instructions](../.github/workflows/README.md)
