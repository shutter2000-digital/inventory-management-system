# IMS backend

Use .NET SDK **10.0.404** with ASP.NET Core runtime **10.0.15**. Run the commands from the IMS repository root.

## Projects

| Project | Direct application references |
| --- | --- |
| `src/Inventory.Domain` | None |
| `src/Inventory.Application` | Domain |
| `src/Inventory.Infrastructure` | Application, Domain |
| `src/Inventory.Api` | Application, Infrastructure |
| `tests/Inventory.UnitTests` | Checks the project boundaries |
| `tests/Inventory.IntegrationTests` | Exercises the HTTP host and disposable PostgreSQL |

## Run locally

Copy the root environment example and set its three distinct local passwords as described in the [infrastructure guide](../infra/README.md), then start PostgreSQL.

```sh
docker compose --env-file .env -f infra/compose.yaml up -d --wait postgres
dotnet restore backend/Inventory.slnx --locked-mode
```

Set the connection strings in the API terminal. The database name and port shown are the defaults. Substitute the passwords from your own `.env`. Bash example:

```sh
export ConnectionStrings__InventoryMigrations='Host=127.0.0.1;Port=55432;Database=ims_dev;Username=ims_migrator;Password=YOUR_MIGRATOR_PASSWORD'
export ConnectionStrings__InventoryRuntime='Host=127.0.0.1;Port=55432;Database=ims_dev;Username=ims_runtime;Password=YOUR_RUNTIME_PASSWORD'
dotnet run --project backend/src/Inventory.Api --no-launch-profile -- --migrate
unset ConnectionStrings__InventoryMigrations
dotnet run --project backend/src/Inventory.Api
```

PowerShell example:

```powershell
$env:ConnectionStrings__InventoryMigrations = 'Host=127.0.0.1;Port=55432;Database=ims_dev;Username=ims_migrator;Password=YOUR_MIGRATOR_PASSWORD'
$env:ConnectionStrings__InventoryRuntime = 'Host=127.0.0.1;Port=55432;Database=ims_dev;Username=ims_runtime;Password=YOUR_RUNTIME_PASSWORD'
dotnet run --project backend/src/Inventory.Api --no-launch-profile -- --migrate
Remove-Item Env:ConnectionStrings__InventoryMigrations
dotnet run --project backend/src/Inventory.Api
```

The API launch profile uses <http://localhost:5080>. `/health/live` reports process health and `/health/ready` checks database and migration readiness. Use `/openapi/v1.json` in Development. Regular API startup leaves migrations to the explicit command.

## Author migrations

```sh
dotnet tool restore
dotnet ef migrations add MigrationName --project backend/src/Inventory.Infrastructure --startup-project backend/src/Inventory.Api --output-dir Persistence/Migrations
```

Use the migrator connection and review the generated files and SQL before applying a change. The foundation migration creates the `ims`, `identity` and `control` schemas. See [ADR-005](../docs/adr/005-same-origin-and-local-persistence.md) for database ownership and the pending business schema decisions.

## Tests and troubleshooting

```sh
dotnet build backend/Inventory.slnx --no-restore
dotnet test backend/tests/Inventory.UnitTests --no-build
dotnet test backend/tests/Inventory.IntegrationTests --no-build
```

Integration tests use ASP.NET Core's in-process host and Testcontainers. Check that Docker is running in Linux container mode if PostgreSQL tests fail to initialize. For a local readiness failure, check the Compose health status, database name, port, runtime password and migration command outcome. See the [infrastructure guide](../infra/README.md) for changes to an existing local volume.
