# IMS frontend

Use Node.js **24.23.0** and pnpm **11.9.0**. Run the commands from the IMS repository root.

```sh
pnpm --dir frontend install --frozen-lockfile
pnpm --dir frontend dev
```

Open <http://localhost:5173>. Start the API using the [backend guide](../backend/README.md). Vite proxies application API requests and liveness to <http://localhost:5080>. Set `VITE_API_PROXY_TARGET` in the Vite terminal or `frontend/.env.local` if the API uses a different local port. The built SPA requests these paths on its current origin. The [infrastructure guide](../infra/README.md) covers the optional same-origin Compose configuration.

The [PowerShell launcher](../infra/README.md#launcher-modes) can run both host processes with hot reload or serve the built SPA and API through Compose. Set `IMS_FRONTEND_PORT` and `IMS_API_PORT` for launcher-managed host ports. The launcher passes the proxy target to Vite and keeps database settings in backend or operator processes.

## Source layout

| Path | Contents |
| --- | --- |
| `src/app/` | Application router, providers and shell |
| `src/components/ui/` | Committed shadcn/ui components |
| `src/components/shared/` | Shared page and state components |
| `src/lib/` | HTTP client and shared utilities |
| `src/features/` | Folders reserved for subsequent feature work |

Use the `@/` alias for imports from `src/`. See [ADR-008](../docs/adr/008-radix-shadcn-ui.md) for the registry choice and component conventions. The package manifest pins direct dependencies and the lockfile records the complete install.

## Verification

```sh
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
```

Vitest exercises the shell, providers and API error handling. If liveness is unavailable in the app, check that the API is listening on port 5080 and that ports 5080 and 5173 are free before starting the two development servers. If PowerShell blocks the pnpm script shim, run `pnpm.cmd` in the same commands.
