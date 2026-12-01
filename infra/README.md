# Local infrastructure

Use Docker with Linux containers and the Compose plugin with `--wait` support. The database image is PostgreSQL **18.7**, the API image uses .NET SDK **10.0.404** and ASP.NET Core **10.0.15**, and the web build uses Node.js **24.23.0** and pnpm **11.9.0**. Run these commands from the IMS repository root.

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

The default `ims-dev` Compose project stores local data in its `postgres-data` volume. PostgreSQL creates the database and roles when initializing that volume. Apply the baseline with the [host migration command](../backend/README.md#run-locally) or the container migration service.

## Same-origin containers

```sh
docker compose --env-file .env -f infra/compose.yaml --profile app run --build --rm migrate
docker compose --env-file .env -f infra/compose.yaml --profile app up -d --build web
docker compose --env-file .env -f infra/compose.yaml --profile app ps
```

Open <http://localhost:8080>. The web container serves the SPA and proxies `/api` and `/health/live` to the internal API. Database readiness stays on the internal API. The migration service and API each receive only their own database credential.

Use `docker compose --env-file .env -f infra/compose.yaml --profile app down` to stop and remove containers while retaining local data.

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
- If port 55432 or 8080 is already in use, choose a free loopback port in `.env` and use the matching value in host connections or the browser.
- Use `docker compose --env-file .env -f infra/compose.yaml logs postgres` to inspect database initialization. Editing the credentials in `.env` leaves roles in an existing volume unchanged. For a disposable database, `docker compose --env-file .env -f infra/compose.yaml --profile app down --volumes` deletes its data and allows setup to start fresh.
