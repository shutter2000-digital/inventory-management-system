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

Movement history recognizes the signed `adjustment` kind from IMS-027. [Count and adjustment API](../docs/architecture/api-design.md#8-counts-adjustment-and-correction-uc-05-uc-13)

### IMS-018 verification handoff

Use the disposable same-origin stack and synthetic role fixture in the browser verification guide. Run `pnpm --dir tests/e2e test:auth-ui` for the existing staff and catalogue suite and the opening-to-receipt scenarios. Review the desktop, tablet and mobile evidence under `tests/e2e/test-results/ims-017-visual/` or the CI artifact with the same name. [Browser setup](../.github/workflows/README.md)

The [Gate 1 runbook](../docs/testing/gate-1.md) follows the same synthetic materials from catalogue creation through independent opening, verified receipt, restricted lookup and PostgreSQL evidence. The browser suite also exercises a stale draft, rejection, an all-zero batch and recovery after a committed response is interrupted.

## Counts and adjustments (IMS-031, increment A)

| Route | Access and behavior |
| --- | --- |
| `/app/reconciliation/counts` and `/app/reconciliation/counts/:countId` | `counts.read`. Review immutable counts, exact discrepancies, observer evidence and notes. The history supports material and inclusive Colombo date filters. |
| `/app/reconciliation/counts/new` | `counts.record`, `counts.read` and standard stock-balance scope. Choose an active material with approved opening, coordinate stockroom activity, begin the physical observation, then record the exact quantity and optional notes. |
| `/app/reconciliation/counts/:countId/request-adjustment` | `counts.read` for the original evidence and `adjustments.request` plus `adjustments.read` for the request. Review the recorded difference and enter a reason. The server derives the signed quantity. |
| `/app/reconciliation/adjustments` and `/app/reconciliation/adjustments/:adjustmentId` | `adjustments.read`. The queue opens at awaiting approval. Use the status filter for posted and rejected history. Decisions require `adjustments.approve` and a verified actor distinct from the recorded requester. |

Beginning the count captures its physical version. A reservation-only refresh preserves that observation. Changed physical evidence requires a fresh count and a new quantity, including after offsetting movements. Zero and below-reserved observations are valid. Recording a count and requesting a discrepancy leave stock unchanged.

Review the recorded count and request separately from current stock. The reviewer confirms the unchanged request version and records a reason. Approval posts one signed adjustment. Resolve a reservation conflict through the authorized job workflow and refresh the review. Rejecting an outdated request keeps its decision in history and leaves stock unchanged. Catalogue, original-count and posting links use their own read scopes. Where labels or contextual details are unavailable, the record still exposes its permitted evidence.

The application uses the shared durable operation store for all four mutations. Check uncertain outcomes with the original key. A successful status check links to the current authorized record. An original response or same-key replay supplies the original result. Current balances come from a separate live read. Copy operation reference is available for support. [Verification and demo](../docs/testing/ims-031-reconciliation.md)

## Job workflows

IMS-024 uses the committed shadcn components and the same verified session and operation store as stock and catalogue. The generated contracts include IMS-023 readiness and ordinary closure. [Job API](../docs/architecture/api-design.md#7-jobs-and-allocation-uc-02-uc-10-uc-11)

| Route under `/app/jobs` | Workflow | Required access |
| --- | --- | --- |
| `/` | Search by reference or title, filter by lifecycle, sort by updated time or reference, and page through results | `jobs.read` |
| `/new` | Create a draft with zero to 100 distinct active materials | `jobs.read`, `jobs.create` |
| `/:jobId` | Read current requirements, approval provenance, readiness and closure evidence | `jobs.read` |
| `/:jobId/requirements/new` and `/:jobId/requirements/:materialId` | Add or update one positive requirement with a reason | `jobs.read`, `jobs.update` |
| `/:jobId/revisions/:revision` | Read one immutable BOM revision, including first or current approval | `jobs.read` |
| `/:jobId/allocation` | Review read-only initial allocation and optionally confirm activation | Preview uses `jobs.read`, `stock.balance.read`, `materials.read` and standard stock scope. Activation also uses `jobs.activate` and `jobs.reserve`. |
| `/:jobId/reservations` | Read commitments, filter and page reservations, and open one reservation’s paged events | `jobs.read`. Reserve adds `jobs.reserve`, release adds `jobs.release`, and reallocation requires both. |

A draft can contain materials awaiting opening. New material selection requires catalogue access. Each requirement save commits one positive quantity in the material’s base unit and preserves its identity. After a conflict, refresh and compare the recorded requirement with the retained inputs. Titles and references are captured at creation.

Activation records digital BOM approval and reserves the maximum available up to each requirement. Pending opening remains unavailable. Eligible verified zero can activate with a shortage. Confirm the exact preview quantities and versions with a required reason and optional external sign-off. The Factory Manager can approve a self-prepared BOM. A stale plan triggers a fresh preview and requires renewed confirmation. [Confirmed activation ADR](../docs/adr/022-confirmed-job-activation-and-sign-off.md)

Later receipts enter free stock. Reserve against an approved requirement, release a partial or full remainder, or select an active destination with a matching requirement. Release and reallocation require a reason. Reallocation transfers the reviewed quantity in one command. Reserve accepts an optional reason and includes a stock version when the reviewed availability snapshot discloses it. [Reservation ADR](../docs/adr/020-stock-reservations-and-activation-gate.md)

Readiness shows first and current approved quantities, gross issues, reusable returns, net issues, outstanding reservations, unallocated demand, remaining issue demand, coverage and net issuance. Free stock and coverable shortage follow server disclosure. Terminal jobs show current material history alongside separate closure evidence. A later reusable return changes current observations. [Closure ADR](../docs/adr/024-job-readiness-and-normal-closure.md)

Check operation status when a response is uncertain. A 404 keeps the result unresolved. Same-key replay uses the exact request and original verified scope. After an account switch, the original actor can check the stored reminder. Original approval and reservation results stay separate from refreshed job, stock and event queries. Recovery returns authorized job links, including both jobs after reallocation. [Operation recovery contract](../docs/architecture/api-design.md#41-idempotency-contract)

### Job and fulfillment verification

Use the normal disposable Compose stack for `pnpm --dir tests/e2e test:auth-ui`. The job and fulfillment evidence spans desktop, tablet and mobile views in the `ims-024-visual-review`, `ims-025-visual-review` and `ims-026-visual-review` CI artifacts. IMS-026 independently reconciles the tagged staff transactions in PostgreSQL. [Browser setup](../.github/workflows/README.md) · [IMS-025 verification](../docs/testing/ims-025.md) · [Gate 2 verification](../docs/testing/gate-2.md)

## Issue, return and closure workflows

| Route | Staff workflow | Access |
| --- | --- | --- |
| `/app/inventory/issue` | One ordered posting for reserved, unreserved-job and internal-purpose issues | `stock.issue.post` plus standard material, balance and movement history scope. Job lines also need `jobs.read`. |
| `/app/jobs/:jobId/issue` | Issue stock for an active job with its job card selected | Issue grants and `jobs.read` |
| `/app/inventory/movements/:movementId/dispositions` | Inspect the original issue, source unit, remaining capacity and paged disposition history | Standard `stock.movements.read` scope. Job-linked sources also need `jobs.read`. |
| `/app/inventory/returns` and `/app/inventory/returns/:movementId` | Find an original issue or start with a specific original issue, then return physically verified reusable stock | `stock.return.post` plus standard material, balance and history scope. Job-linked sources also need `jobs.read`. |
| `/app/jobs/:jobId/complete` and `/app/jobs/:jobId/cancel` | Record ordinary completion or cancellation when readiness permits | `jobs.read` and `jobs.close` |

Reserved issue lines use exact allocations against the job’s own reservation rows. Use each reservation once per line and review its version. Unreserved job lines show unallocated demand separately from free stock. Internal issues require a meaningful purpose. The review validates totals across repeated material, requirement and reservation selections before posting the whole request. Optional issue reference and notes follow the stock API. New issues and returns use the server’s current Colombo business date. [Stock issues ADR](../docs/adr/021-source-aware-stock-issues.md)

Return discovery uses committed issue movements, bounded paging, and material, date and authorized job filters. Delivery-reference search is specific to receipts. The disposition API supplies historical unit and capacity. Staff confirm the material’s physical suitability and record a reason per ordered line. Repeated sources share capacity, and a competing return requires review of the updated remaining amount. An ineligible original source goes to the Factory Manager. A later usable return can change current net issued on a terminal job. [Reusable returns ADR](../docs/adr/023-reusable-returns-and-issue-dispositions.md)

Completion requires installation, customer handover, material reconciliation and meaningful supervisor evidence. The optional external handover reference can be left blank. Cancellation supports unapproved drafts and active jobs once net issues are zero. Review uses the current readiness token and shows the material reservations that will be released. If a final reusable return makes cancellation eligible, refresh readiness and review again before confirming. The committed closure records the release and its evidence and remains visible separately from current history. [Closure ADR](../docs/adr/024-job-readiness-and-normal-closure.md)

Each confirmed action uses the shared actor-scoped operation store. Retained initial or replayed posting results show ordered lines and committed on-hand, reserved and available values. A recovered status supplies authorized links. Refreshed stock, job and disposition reads show current values. [Operation recovery contract](../docs/architecture/api-design.md#41-idempotency-contract)

Staff screens use material codes, job card references, recorded units and the names available in the authorized view. Job and opening evidence use a readable staff label when the response supplies only an account reference. Use **Copy operation reference** for reconciliation support.

Issue disposition history shows approved post-issue waste and remaining reusable return capacity. Job readiness shows waste and non-waste net issued with the separate settlement blocker. IMS-031 adds dedicated write-off and post-issue waste request and review screens. [IMS-022 compatibility and handoff](../docs/testing/ims-022-waste-writeoff.md)

## In-stock write-offs (IMS-031)

Open **Control ? Stock write-offs**. Staff with the write-off appointment and standard stock access can submit a damage inspection against current stock and physical revisions. The request records quantity, inspection reference, inspection note, and reason. The request leaves stock unchanged pending an independent Director decision.

The review queue shows recorded stock and availability, the requester and the inspection. Approval requires the current review token and sufficient available stock. A stale or insufficient basis leaves rejection available. Once a request is rejected, its original requester can start a linked request with a fresh inspection. The approved result links to the stock posting and movement. Use the operation panel to recover a submission or decision with an uncertain outcome.

Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` against the synthetic PostgreSQL UI stack. [Browser setup](../.github/workflows/README.md)

## Post-issue waste (IMS-031)

Open the original job issue in **Stock movements**, then select **Issue dispositions** and **Request post-issue waste**. Staff need job visibility, full stock access, and the waste request appointment. The form shows the issued amount, reusable returns, recorded waste, and remaining disposition capacity in the recorded material unit. It binds the request to the original issue and the reviewed job and source evidence.

The **Post-issue waste** queue supports an independent Director decision with the required appointment. Approval records a disposition and reduces remaining capacity. The physical stock movement remains the original issue. Stale evidence blocks approval, and rejection records the decision without a stock or capacity change. The requester's next verification can supersede the rejected request.

Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` against the disposable PostgreSQL UI stack. [Browser setup](../.github/workflows/README.md)

## User administration (IMS-032/033)

The screens use the IMS-032 read and mutation endpoints. [Account administration API](../docs/architecture/api-design.md#3-authentication-and-authorization)

| Route under `/app/admin/users` | Workflow | Required access |
| --- | --- | --- |
| `/` | Search by username or display name, filter active or inactive accounts, sort by username or display name, and page through results. The Roles tab (`?view=roles`) lists each role bundle and its permissions. | `users.read` |
| `/:id` | Read one account’s status, roles, pending password change and timestamps. The signed-in administrator’s own account is labelled. | `users.read` |

Responses are parsed with the generated schemas, so fields outside the reviewed account projection never reach the query cache. Account queries use the protected, identity-scoped cache and clear on sign-out, revocation or account switching. A `users.roles.assign`-only account can call the role catalogue but cannot open these pages, because the account list requires `users.read`.

The account list offers creation to staff with `users.create`. Account detail offers status changes to staff with `users.status.manage`. Each action confirms the intent and requires a reason. The status dialog retains the version displayed when opened. A stale result requires closing the dialog and reviewing refreshed data. The shared operation panel checks status or retries the same request if the outcome is unknown.

Creation saves an inactive record without a credential or roles. Activation requires an existing credential. Role assignments are read-only pending the approved role change process. Credential enrollment and recovery remain disabled pending management approval. [Account administration decisions](../docs/requirements/ims-032-account-administration.md)

Run `pnpm --dir frontend test tests/users.test.tsx tests/permissions.test.ts tests/session.test.ts` for account forms and access. Run `pnpm --dir tests/e2e test:auth-ui account-writes.spec.ts` against the migrated disposable UI stack. [Browser setup](../.github/workflows/README.md)

The opt-in local demo adds password links and independently approved role editing for synthetic `demo-` accounts. [Demo setup and browser test](../docs/testing/ims-032-demo-identity.md)

## Receipt corrections (IMS-031)

Open a receipt movement to request a verified deduction against it. **Receipt corrections** lists the requester's own records or the appointed Director's review queue. Detailed evidence, posting links, and decision records use the existing C1 API. Approval is blocked when the receipt or stock basis changes. [Workflow and browser verification](../docs/testing/ims-031-reconciliation.md#receipt-correction-screens-c1)

## Job requirement reductions (IMS-031)

On an active job, select **Request reduction** next to an approved requirement. Review the quantity and current commitments, then record the revised scope evidence and confirm the request. Copy its link for an appointed Director. The individual request screen shows the reviewed evidence, an independent decision, and links to the original and resulting approved BOM revisions. [Browser verification](../docs/testing/ims-031-reconciliation.md#job-requirement-reduction-screens)

## Waste replacements (IMS-031)

Open an approved post-issue waste record or the original issue's disposition history and select **Request replacement**. Check unused waste, remaining usable demand and current available stock before submitting. Share the individual request link with an appointed Director. The decision page links to the resulting replacement posting and movement. Job readiness lists effective replacement issues separately from ordinary demand. [Workflow verification](../docs/testing/ims-031-reconciliation.md#waste-replacement-screens)

## Audit viewers (IMS-037)

| Route | Shows | Required access |
| --- | --- | --- |
| `/app/audit/business` | Business events, such as stock postings and catalogue changes | `audit.business.read` (Management Approver under the interim Q-03f policy) |
| `/app/audit/security` | Sign-in, session, denial and account authorization events | `audit.security.read` (System Administrator) |

Each route has its own guard and navigation entry. Neither permission grants the other, so a System Administrator has no business history by default. The list uses server paging, newest first, with the shared table. Filters are exact action, actor account ID, target type and target ID, and whole UTC days. Filters are validated with the API's rules before a request, and an invalid URL filter is explained without a request. There is no free-text search.

Details open in a read-only side panel and show only what the API returned after server redaction. Each withheld value is listed by path and reason. The value itself never reaches the browser. There is no edit, delete or export action. Requests use `cache: "no-store"` in addition to the API's `no-store` header. Results are kept only in memory under the identity-scoped `protected` query key, are dropped 30 seconds after leaving the screen, and are cleared on sign-out. Nothing is written to logs or browser storage. Run `pnpm --dir tests/e2e test:auth-ui audit.spec.ts` against the disposable Compose UI database; screenshots are written to `tests/e2e/test-results/ims-037-visual/`. [Audit API decision](../docs/adr/025-audit-read-api.md)

## Verification

IMS-035 adds `/app/dashboard` and `/app/reports` for Management Approvers and Factory Managers with current report and source grants. Use the report view links for current stock and low stock, movements, job usage and shortages, returns and wastage, count observations, and adjustments. Filters and paging are server-side. Search text stays in memory. The UI displays exact quantities with their recorded units and shows server totals by base unit across the entire filtered balance set.

Current balances show the server read timestamp in Colombo time. Movement dates select committed activity and do not reconstruct an as-of balance. Pending opening, verified zero, and missing thresholds stay distinct. Job usage shows approved post-issue waste, which is part of net issued and caused no further stock change. The returns and wastage view lists reusable returns, in-stock write-offs and post-issue waste with their stock effect and per-material totals. **Print** uses the browser and adds the report name, filters and Colombo print time; only the visible page prints. With `reports.export`, **Download CSV** exports every row matching the current filters (up to 10,000) as an Excel-compatible file; the server repeats all checks and records each export in the security audit. Dedicated PDF output remains subject to Q-09c.

Run `pnpm --dir frontend test tests/reporting.test.tsx tests/permissions.test.ts` for scope, paging, date validation, exact quantities and access loss. Run `pnpm --dir tests/e2e test:auth-ui reporting.spec.ts` against the disposable, migrated UI stack described in the [browser verification guide](../.github/workflows/README.md).

```sh
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
```

Vitest covers credentials, route guards, identity-scoped caches, catalogue projections, exact quantities, and mutation recovery. The disposable same-origin Playwright run exercises the real API and database with synthetic accounts and records. Open `tests/e2e/test-results/ims-013-visual/` locally or download the `ims-013-visual-review` artifact from the browser CI job. If session verification is unavailable, check that Vite can reach the API on the configured proxy target. If PowerShell blocks the pnpm script shim, run `pnpm.cmd`. [Playwright and screenshot instructions](../.github/workflows/README.md)
