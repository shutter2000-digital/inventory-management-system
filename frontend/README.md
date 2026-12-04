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
| `src/lib/api/` | Shared same-origin fetch client and generated contracts |
| `src/lib/auth/`, `src/lib/navigation/` | Session coordinator, permission predicates and route catalogue |
| `src/features/auth/` | Staff sign-in, mandatory and voluntary password changes, and account summary |

Use the `@/` alias for imports from `src/`. Use the committed Radix Lyra components and Mist tokens from preset `b7C9wSgHS`. The package manifest pins direct dependencies and the lockfile records the complete install. [Design-system guide](../docs/design/design-system.md) · [ADR-013](../docs/adr/013-staff-frontend.md)

## API client

`src/lib/api/generated/` contains the generated TypeScript types and Zod validators. The application provider owns one auth client and its CSRF lifecycle. Use `useAuthSession()` for session-aware UI and the shared API client for feature requests. Pass TanStack Query's `signal` to reads. The session coordinator checks the server after an uncertain credential outcome. [Contract workflow](../backend/README.md#maintain-the-http-contract)

`ApiError` carries the HTTP status, stable code, structured problem and Retry-After information. Cancellation preserves the abort reason. Queries and mutations have retries disabled. Use the identity scope for protected operation cache entries. For future supported business mutations, retain the same operation key and payload for explicit recovery. Durable replay belongs to IMS-014.

Use synthetic fixtures isolated in tests for planned endpoints. Validate implemented fixtures with the generated schemas and replace provisional fixtures when the actual endpoint is generated.

## Add a feature page

For an uncertain business result, call GET `/api/v1/operations/{clientOperationId}` with the existing same-origin client and the generated `zGetOperationStatusResponse` schema. Use a protected query key scoped to the current staff identity and forward its abort signal. A 404 leaves the result unknown. Retain the original key and unchanged payload in the same identity scope for an authorized retry. [Operation recovery contract](../docs/architecture/api-design.md#41-idempotency-contract)

IMS-013 can use the generated supplier list, detail and mutation contracts. Treat contact fields and notes as nullable and render the server-authorized projection. Use the opaque supplier UUID for selection and history, the display code for search and the string revision for updates and archive. [Supplier API](../docs/architecture/api-design.md#5-catalogue-suppliers-and-stock-reads)

IMS-017 can use the generated opening contracts for drafts, submission and decisions. Display the observation date separately from the effective posting date. An approval with a null posting ID and no movements can still establish verified zero stock. [Opening API](../docs/architecture/api-design.md#9-opening-stock-and-optional-imports-uc-12)

1. Add the reviewed DTOs and operation bindings. Decide the server and frontend capability requirements together.
2. Register a lazy `/app/*` route under `ProtectedRoute` and wrap the feature route in `PermissionRoute`. Add the label, group, icon, permission and availability to `src/lib/navigation/registry.ts`.
3. Compose with `PageHeader`, Cards, fields, table and status primitives from the design system. Keep feature-specific fields, state and queries under its feature directory.
4. Start protected requests in the guarded feature after it receives a verified scope. React Router loaders can run before the guard renders. Use `protectedQueryKey(session.scope, "feature", ...filters)` for protected query and mutation keys. Pass the query's `signal` to reads, and supply `session.scope.signal` for operations that support cancellation. Keep sensitive caches in memory.
5. Test direct navigation, empty and unavailable states, effective permission loss, keyboard access and reflow. Use server-approved DTO projections for restricted viewers.

The entry point `/` resolves the session. `/login` is public, `/app/change-password` supports restricted and ordinary sessions, and `/app` and `/app/account` require a fully verified session. Vite development also provides authenticated `/app/system-status` and `/app/design-system`. The coordinator checks the session on entry, after sign-in, on focus at most once every 30 seconds, on cross-tab invalidation and on explicit refresh. [Session lifecycle](../docs/adr/013-staff-frontend.md)

## Verification

```sh
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
```

Vitest covers credential forms, route guards, identity-scoped caches and API error handling. If session verification is unavailable, check that Vite can reach the API on the configured proxy target. If PowerShell blocks the pnpm script shim, run `pnpm.cmd`. [Playwright and screenshot instructions](../.github/workflows/README.md)
