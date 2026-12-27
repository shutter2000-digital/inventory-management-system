# Development infrastructure

For isolated browser tests, the proposed backup schedule, restoration checks and deployment prerequisites see the [operations runbook](../docs/release/operations.md). The browser Compose overrides are exclusively for disposable synthetic runs.

The preferred daily setup runs API and Vite on the host with Neon PostgreSQL. It avoids the resource cost of running Docker and a local database. Local PostgreSQL and same-origin container modes use Docker with Linux containers and the Compose plugin with `--wait` support. CI uses disposable local PostgreSQL and independent synthetic credentials.

Docker pins PostgreSQL **18.7**, .NET SDK **10.0.405**, ASP.NET Core **10.0.16**, Node.js **24.23.0**, and pnpm **11.9.0**. Use PowerShell 7 for the launcher. Host mode recommends the pinned versions and warns when installed versions differ or a version check fails. .NET selects the latest installed stable SDK in the 10.0 release. Restore, build, and startup still report errors from incompatible tools.

## Launcher modes

Copy `.env.example` to `.env` under the repository root and fill in the settings for the selected database. The launcher resolves files relative to the scripts. It treats the file as literal `NAME=value` assignments with optional quotes and comments. An existing process environment variable takes precedence over the same key in the file.

```powershell
.\scripts\dev.ps1 -Mode Host -Database Neon
.\scripts\dev.ps1 -Mode Host -Database Local
.\scripts\dev.ps1 -Mode Docker -Database Local
.\scripts\dev.ps1 -Mode Docker -Database Neon
```

Running `.\scripts\dev.ps1` alone selects Host + Neon. Host mode waits for the API to respond before starting Vite, then streams timestamped backend and frontend logs in the foreground with hot reload. Use Ctrl+C to end the session. Docker mode shows up to 20 recent lines per service when the same-origin application is ready, then returns with the containers running.

On Windows, the launcher uses the built-in Windows PowerShell worker to keep child processes in their supervised job when PowerShell 7 comes from the Microsoft Store.

Logs are on by default. Add `-NoLogs` to hide service logs and routine setup output while keeping startup progress, warnings, and failure summaries visible.

To stop a tracked session from another terminal, use the corresponding command.

```powershell
.\scripts\stop-dev.ps1 -Mode Host
.\scripts\stop-dev.ps1 -Mode Docker
```

Add `-Migrate` to apply migrations before startup. A normal launch waits for readiness and explains the migration command if the schema is pending. The default readiness window is 120 seconds. For a slow database cold start, use `-StartupTimeoutSeconds 180`. Provision an initial administrator separately. [Bootstrap instructions](../backend/README.md#provision-the-first-administrator)

The launcher tracks its own resources under ignored `private/dev/`. Host + Local starts only PostgreSQL in Docker. Docker + Neon uses a separate Compose file with API and web services. Launcher-created projects are scoped to their mode, database type, and checkout, with separate persistent local volumes. Normal shutdown retains those volumes. If Windows blocks script execution, invoke `pwsh -NoProfile -ExecutionPolicy Bypass -File .\scripts\dev.ps1` for that process.

Both Docker profiles use `LocalDevelopment` with the web port published on loopback and a private API network. The API persists its local Data Protection key ring to the `auth-keys` volume. Ordinary shutdown preserves existing sessions and their keys. Deleting this volume invalidates the associated cookies. Production authentication requires HTTPS and a protected key ring. [Production settings](../backend/README.md#staff-authentication)

| Setting | Default |
| --- | --- |
| `IMS_API_PORT` | 5080 for host API |
| `IMS_FRONTEND_PORT` | 5173 for host Vite |
| `IMS_WEB_PORT` | 8080 for same-origin containers |
| `IMS_POSTGRES_PORT` | 55432 for local PostgreSQL |

## Set up a Neon development branch

1. In Neon, create a dedicated synthetic development project or branch and database, selecting PostgreSQL 18 to match integration tests. Choose a **direct** endpoint and connect to the selected database using its authorized owner account. Authenticate with a password prompt or your approved local secret mechanism.
2. From the IMS repository in an interactive `psql` session, apply the role script. It creates restricted roles with login disabled and grants the migration role schema-creation access in this database. The script expects a fresh database branch with these role names available.

   ```sql
   \i infra/postgres/neon-roles.sql
   ```

   Initialize each password with a distinct temporary secret supplied through an approved local secret mechanism. Neon’s SQL password command requires plaintext, and psql `\password` sends a hash. Use a short-lived psql session with secret injection rather than typing plaintext in a saved command. The initial values may appear in PostgreSQL query diagnostics. Rotate them through the Neon Console, CLI or API before enabling login. Neon applies the reset as a SCRAM verifier. [Neon SQL role management](https://neon.com/docs/manage/roles#manage-roles-with-sql)

   ```sql
   \getenv migrator_initial IMS_MIGRATOR_INITIAL_PASSWORD
   \getenv runtime_initial IMS_RUNTIME_INITIAL_PASSWORD
   ALTER ROLE ims_migrator PASSWORD :'migrator_initial';
   ALTER ROLE ims_runtime PASSWORD :'runtime_initial';
   \unset migrator_initial
   \unset runtime_initial
   ```

   After rotation, enable login. Remove the temporary values from the operator environment and use the distinct rotated credentials for the application connections.

   ```sql
   ALTER ROLE ims_migrator LOGIN;
   ALTER ROLE ims_runtime LOGIN;
   ```

   If these roles already exist, review their effective privileges and ownership using the [Neon role hardening plan](neon-role-hardening.md).

3. Copy the direct host and database from the connection details and use the separately set passwords for the two roles. In the ignored root `.env`, set `DATABASE_URL` for `ims_runtime` and `DATABASE_MIGRATION_URL` for `ims_migrator`. Use the form `postgresql://ims_runtime:PERCENT_ENCODED_PASSWORD@DIRECT_NEON_HOST/DEV_DATABASE?sslmode=require&channel_binding=require`. Keep the owner credential for setup operations.
4. Run `.\scripts\dev.ps1 -Mode Host -Database Neon -Migrate` to apply migrations and start the application. Check readiness at <http://localhost:5080/health/ready> and open <http://localhost:5173>.
5. In a dedicated PowerShell terminal, provision the synthetic administrator with the runtime connection and masked password input. Subsequent launches use `.\scripts\dev.ps1`. [Bootstrap instructions](../backend/README.md#provision-the-first-administrator)

### Connection settings

The resolver accepts native Npgsql connection strings or `postgresql://` and `postgres://` URLs with one host and an explicit username, password, and database. Percent-encode reserved characters in the username, password and database components. URL options are `sslmode`, `channel_binding`, `application_name`, and `connect_timeout`. Unknown, duplicate or unsafe options cause a sanitized error. For Neon, the resolver upgrades `sslmode=require` (or omitted SSL mode) to `VerifyFull`, which validates the certificate and hostname. Use the direct endpoint for both credentials. The runtime pool has a zero minimum and at most five connections for Neon. Neon migrations use a non-pooled connection.

| Purpose | Canonical setting | Alias |
| --- | --- | --- |
| Runtime | `ConnectionStrings__InventoryRuntime` | `DATABASE_URL` |
| Migration | `ConnectionStrings__InventoryMigrations` | `DATABASE_MIGRATION_URL` |

A nonblank canonical value wins, including when invalid. A missing migration setting fails explicitly. Runtime credentials use the reviewed migration grant allowlist. Permission definitions and predefined bundles are read-only to runtime. Guarded account transitions can remove account memberships, revoke sessions and insert security audit records. Schema DDL and future business tables require separate grants and review. The browser and the web container have no database settings.

## Seed test accounts

After migrations, run the seed command from PowerShell 7. Neon is the default. Use the direct runtime connection for a dedicated Neon development branch and set `IMS_NEON_SEED_BRANCH_ID` to its `br-…` ID in the same ignored env file. The command verifies the branch ID on the connection used for the seed transaction. Use `-EnvFile` when the development settings live in a separate file.

```powershell
.\scripts\seed-test-accounts.ps1
.\scripts\seed-test-accounts.ps1 -EnvFile .\private\dev\neon-development.env
```

For a migrated local PostgreSQL database, choose Local. It uses the local host port and runtime password from the launcher configuration. If the launcher is still running, use a second terminal.

```powershell
.\scripts\seed-test-accounts.ps1 -Database Local
.\scripts\seed-test-accounts.ps1 -Database Local -EnvFile .\private\role-demo\compose.env
```

The script creates one active synthetic account per predefined role in an empty, migrated Identity database. Each account receives a different generated password. Open the credential sheet at the printed path under `private/dev/test-accounts/`. The accounts can sign in immediately for role testing. Reruns preserve the complete demo role set and its credentials. Use a dedicated empty test database if other staff accounts are present.

## Local variables

Copy `.env.example` to `.env` and set three distinct local-only passwords. The file is ignored by Git.

| Variable | Purpose or default |
| --- | --- |
| `IMS_POSTGRES_ADMIN_PASSWORD` | Password for the local bootstrap administrator `ims_admin` |
| `IMS_POSTGRES_MIGRATOR_PASSWORD` | Password for `ims_migrator`, which owns schema changes |
| `IMS_POSTGRES_RUNTIME_PASSWORD` | Password for `ims_runtime`, which serves API requests |
| `IMS_POSTGRES_DATABASE` | Local database name, defaults to `ims_dev` |
| `IMS_POSTGRES_PORT` | PostgreSQL host port on loopback, defaults to `55432` |
| `IMS_WEB_PORT` | Same-origin web host port on loopback, defaults to `8080` |

```sh
docker compose --env-file .env -f infra/compose.yaml --profile app config --quiet
docker compose --env-file .env -f infra/compose.yaml up -d --wait postgres
```

The manual `ims-dev` Compose project stores local data in its `postgres-data` volume. PostgreSQL creates the database and roles when initializing that volume. The Identity migration grants the allowlisted runtime access and removes the foundation default grant on future public tables. Apply migrations with the [host migration command](../backend/README.md#run-locally) or the container migration service.

## Same-origin containers

```sh
docker compose --env-file .env -f infra/compose.yaml --profile app run --build --rm migrate
docker compose --env-file .env -f infra/compose.yaml --profile app up -d --build web
docker compose --env-file .env -f infra/compose.yaml --profile app ps
```

Open <http://localhost:8080>. The web container serves the SPA and proxies `/api` and `/health/live` to the internal API. Database readiness stays on the internal API. The migration service and API each receive only their own database credential.

Use `docker compose --env-file .env -f infra/compose.yaml --profile app down` to stop and remove containers while retaining local data.

## Production planning

Use company-owned and funded infrastructure accounts and an authorized IMS subdomain. Cloud hosting is preferred. Management approves provider, recurring budget, private PostgreSQL connectivity and the named internal or external IT support owner. The proposed topology uses HTTPS on one origin with separate runtime and migration accounts, protected persistent keys/state and encrypted backups. Use authorized staging to rehearse migrations and access controls with synthetic records.

Automate daily PostgreSQL backups and perform an isolated restore rehearsal. Record the recovered backup point, restore start, service and integrity verification times, owner, and ledger/projection, grant and operation-recovery checks. Measure RPO against a maximum of 24 hours and RTO against the agreed target within 4–8 business hours. Rotate backups separately from retaining operational, audit and operation receipt records. Company expectation is approximately 5–7 years minimum pending record-class policy. Approve retention and access before introducing data pruning.

IMS-042 owns deployment and restore evidence, IMS-043 owns device/workflow UAT, and IMS-044/045 own training and handover. Obtain company authorization, signed physical count and approved opening, named roles and documented support before live use. [Company decisions](../docs/requirements/company-validation.md#q-11--production-ownership-and-recovery)

## Isolated Playwright smoke test

The harness pins Playwright **1.65.1** and uses its matching Chromium build.

```sh
pnpm --dir frontend install --frozen-lockfile
pnpm --dir tests/e2e install --frozen-lockfile
pnpm --dir tests/e2e exec playwright install --only-shell chromium
pnpm --dir tests/e2e test
```

The local harness starts a dedicated Vite server and API on loopback ports 55173 and 55080. It verifies the foundation page and API liveness with cleared database connection settings. CI sets `IMS_E2E_BASE_URL` to the origin of a separate, migrated Compose project with a disposable database. To run the same browser checks against your running Compose application, set `IMS_E2E_BASE_URL=http://127.0.0.1:8080` in the test terminal before running the last command.

## Troubleshooting

- Check the Docker engine with `docker version` and the services with `docker compose --env-file .env -f infra/compose.yaml --profile app ps`.
- If a launcher port is in use, follow the displayed commands to identify the listener before stopping it. To keep it running, choose a free loopback port in `.env`.
- For Neon connection errors, check the direct host, percent encoding, database name, role credentials, certificate trust, network access and branch compute state. Readiness remains unavailable until migrations are complete and the runtime role can read the required tables. Rerun with `-Migrate` using the migrator connection as needed.
- Use `docker compose --env-file .env -f infra/compose.yaml logs postgres` to inspect database initialization. Editing the credentials in `.env` leaves roles in an existing volume unchanged. For a disposable database, `docker compose --env-file .env -f infra/compose.yaml --profile app down --volumes` deletes its data and allows setup to start fresh.

Run `pwsh -File scripts/tests/dev-launcher.Tests.ps1 -VerifyCompose` to verify launcher safeguards and both Compose configurations. CI and local integration tests use Docker. Live Neon verification requires an explicitly authorized dedicated development target. [Neon development decision](../docs/adr/009-neon-development.md)
