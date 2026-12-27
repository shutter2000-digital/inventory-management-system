# Inventory Management System

Internal inventory system for Shutter 2000 Plus (Pvt) Ltd. The demonstration covers named access, catalogue, independent opening, receipts, job allocation, issues, returns, stock controls, scoped reporting and audit. **Demonstration only.** Company acceptance, verified opening and authorization for live use remain outstanding.

[Staff guide](docs/release/staff-guide.md) · [Walkthrough and business measures](docs/release/uat.md) · [Setup and recovery](docs/release/operations.md) · [Handover](docs/release/handover.md)

[Verification results](docs/testing/verification-update.md) · [Gate 1 evidence](docs/testing/gate-1.md) · [Company decisions](docs/requirements/company-validation.md) · [Backlog](docs/planning/development-backlog.md) · [Frontend guide](frontend/README.md)

## Prerequisites

- A stable .NET 10 SDK. The tested version is **10.0.405** with ASP.NET Core runtime **10.0.16**.
- Recommended Node.js **24.23.0** and pnpm **11.9.0**. Install pnpm with `npm install --global pnpm@11.9.0`.
- PowerShell **7** for the development launcher.
- Docker with Linux containers and the Compose plugin with `--wait` support for local PostgreSQL, containerized modes, and PostgreSQL integration tests. Compose and Testcontainers use PostgreSQL **18.7**. Host + Neon runs without Docker.

On Windows PowerShell, use `npm.cmd` and `pnpm.cmd` if the execution policy blocks the corresponding PowerShell shims.

## Start development

Copy `.env.example` to the ignored `.env` and configure the selected database. The preferred daily workflow uses a dedicated Neon development branch and runs the API and Vite on the host. Use `-Migrate` to apply migrations explicitly. Follow the [Neon and local setup](infra/README.md).

```powershell
Copy-Item .env.example .env
.\scripts\dev.ps1 -Mode Host -Database Neon -Migrate
```

Host mode serves Vite at <http://localhost:5173> and the API at <http://localhost:5080>. Docker mode uses <http://localhost:8080>. Both support Local and Neon databases. Ctrl+C ends a foreground host session. To stop a launcher session from another PowerShell terminal, run `.\scripts\stop-dev.ps1 -Mode Host` or `.\scripts\stop-dev.ps1 -Mode Docker`.

For testing all five staff roles, run `.\scripts\seed-test-accounts.ps1` after migrating a dedicated Neon development branch or local database. The command prints the location of the private credentials sheet. [Test account setup](infra/README.md#seed-test-accounts)

To test the initial administrator flow, use the explicit bootstrap command on a fresh database. Open `/login` with the temporary credentials, follow the password-change screen, then sign in again. The workspace provides an account summary and sign-out menu. [Backend operator instructions](backend/README.md#provision-the-first-administrator) · [Staff authentication](backend/README.md#staff-authentication)

Use the catalogue's PostgreSQL integration fixtures to exercise materials, categories, units, pending-opening positions and suppliers with synthetic staff and data. IMS-013 owns the catalogue and supplier screens. [Catalogue testing](backend/README.md#verify-the-catalogue-with-synthetic-data) · [Supplier testing](backend/README.md#verify-suppliers-with-synthetic-data)

The staff workspace supports manual opening and independent approval, verified stock receipts, current balances, active-code availability and physical movement history. The browser suite runs the opening-to-receipt workflow on disposable PostgreSQL with synthetic staff. [Inventory screens](frontend/README.md#opening-and-stock-screens) · [Browser testing](.github/workflows/README.md)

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

The backend integration suite requires a running Docker engine. The CI workflow runs the browser smoke, generated auth contract and staff UI suites on disposable Compose stacks. [Browser verification instructions](.github/workflows/README.md)

After a contract change, run `.\scripts\generate-api.ps1` from PowerShell 7 or `node frontend/scripts/generate-api.mjs` from the repository root. Append `-Check` or `--check` respectively to verify the committed output. Contract generation uses the locked backend build and frontend install and works without a database. [Endpoint and contract workflow](backend/README.md#maintain-the-http-contract)

## Repository structure

| Path | Contents |
| --- | --- |
| `backend/` | .NET solution, API, application, domain, infrastructure, unit and PostgreSQL integration tests |
| `frontend/` | React/Vite SPA, shadcn/ui components, API client infrastructure and Vitest tests |
| `infra/` | Local PostgreSQL, database role initialization and optional same-origin proxy |
| `scripts/` | PowerShell development startup and shutdown |
| `tests/e2e/` | Playwright full-stack, authentication contract and staff UI tests |
| `.github/workflows/` | Pull request and push verification |
| `docs/` | Requirements, architecture, design, backlog and ADRs |

Use [AGENTS.md](AGENTS.md) for architecture and contribution rules. Local configuration and fixtures must use synthetic data and credentials.

## Contributors and handover
Track individual work through issues and reviewed PRs. Live use requires company approval, verified opening, named access and infrastructure ownership, backup/restore rehearsal, a user guide and hands-on training. [Company deployment requirements](infra/README.md#production-planning)
