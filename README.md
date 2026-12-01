# Inventory Management System

Company-approved internal inventory digitalization project for Shutter 2000 Plus (Pvt) Ltd. The development foundation contains an ASP.NET Core API, a React SPA and a PostgreSQL schema baseline. The application shows a foundation screen and API liveness. The [development backlog](docs/planning/development-backlog.md) tracks business capabilities and the company decisions that gate them.

## Prerequisites

- .NET SDK **10.0.404** with ASP.NET Core runtime **10.0.15**.
- Node.js **24.23.0** and pnpm **11.9.0**. Install pnpm with `npm install --global pnpm@11.9.0`.
- Docker with Linux containers and the Compose plugin with `--wait` support. Local verification uses Docker Engine **29.5.2** and Compose **5.1.3**. Compose and Testcontainers use PostgreSQL **18.7**.

On Windows PowerShell, use `npm.cmd` and `pnpm.cmd` if the execution policy blocks the corresponding PowerShell shims.

## Start the containerized development application

From the IMS repository root, copy `.env.example` to `.env` (`Copy-Item .env.example .env` in PowerShell, or `cp .env.example .env` in Bash). Set the three password variables to **distinct, local-only** values. Random hexadecimal strings work in both the shell and PostgreSQL connection strings. See the [infrastructure guide](infra/README.md) for the variable list and reset procedure.

```sh
docker compose --env-file .env -f infra/compose.yaml --profile app run --build --rm migrate
docker compose --env-file .env -f infra/compose.yaml --profile app up -d --build web
```

Open <http://localhost:8080>. The application and its API share that origin. Use the local [backend setup](backend/README.md) and [frontend setup](frontend/README.md) for a faster reload cycle with the host SDKs and only PostgreSQL in Compose.

## Checks

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet build backend/Inventory.slnx --no-restore
dotnet test backend/Inventory.slnx --no-build
pnpm --dir frontend install --frozen-lockfile
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
docker compose --env-file .env -f infra/compose.yaml --profile app config --quiet
```

The backend integration suite requires a running Docker engine. The [infrastructure guide](infra/README.md) covers the isolated Playwright smoke test.

## Repository structure

| Path | Contents |
| --- | --- |
| `backend/` | .NET solution, API, application, domain, infrastructure, unit and PostgreSQL integration tests |
| `frontend/` | React/Vite SPA, shadcn/ui components, API client infrastructure and Vitest tests |
| `infra/` | Local PostgreSQL, database role initialization and optional same-origin proxy |
| `tests/e2e/` | Playwright full-stack smoke test |
| `.github/workflows/` | Pull request and push verification |
| `docs/` | Requirements, architecture, design, backlog and ADRs |

Use [AGENTS.md](AGENTS.md) for architecture and contribution rules. Local configuration and fixtures must use synthetic data and credentials.

## Contributors and handover
Track individual work through issues and reviewed PRs. Record actual contributions and maintain approved setup, demo and handover instructions. Publication and licensing require company approval.
