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

### IMS-017 stock handoff

- Select receipt materials with `active=true&openingStatus=established` and suppliers with `active=true`. Require a delivery reference and show the conditional exception field when no supplier applies. Use exact quantity strings and the material’s indicated precision. Preserve input order for multi-line review and map `lines[i].quantity` errors to that submitted row. [Receipt API](../docs/architecture/api-design.md#verified-receipts)
- Use generated `PostStockReceipt` with `BusinessCommand`. Show the committed `OperationResultDto` and link its `stock_posting` and `stock_movement` references. On an uncertain result retain the UUID, consult operation status and use only the original payload for an explicit retry. Invalidate identity-scoped balances, movements and selected material availability after a confirmed commit. The original result is a committed snapshot. [Operation recovery](../docs/architecture/api-design.md#41-idempotency-contract)
- Use the full stock balance list for standard scope and the code-only stock lookup for Operational Viewer. Present null availability as pending opening and an established zero as zero. Respect the four low-stock statuses together with lifecycle and show archived rows distinctly. In the opening approval flow, a null posting ID and empty movement list can still mean verified zero. [Stock reads](../docs/architecture/api-design.md#5-catalogue-suppliers-and-stock-reads) · [Opening API](../docs/architecture/api-design.md#9-opening-stock-and-optional-imports-uc-12)
- Use server-paged movement filters for material, movement kind and effective date. Add supplier and delivery-reference filters only with `suppliers.read`. Read the posting when expanding a history entry and keep the server’s line order. Display the business effective date separately from the recorded time. Use explicitly scoped supplier summaries for names and keep current catalogue labels distinct from the recorded quantities and source IDs. Restricted visibility and supplier disclosure remain provisional under IMS-001. [Receipt and visibility ADR](../docs/adr/018-stock-receipt-evidence-and-visibility.md)

## Verification

```sh
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
```

Vitest covers credentials, route guards, identity-scoped caches, catalogue projections, exact quantities, and mutation recovery. The disposable same-origin Playwright run exercises the real API and database with synthetic accounts and records. Open `tests/e2e/test-results/ims-013-visual/` locally or download the `ims-013-visual-review` artifact from the browser CI job. If session verification is unavailable, check that Vite can reach the API on the configured proxy target. If PowerShell blocks the pnpm script shim, run `pnpm.cmd`. [Playwright and screenshot instructions](../.github/workflows/README.md)
