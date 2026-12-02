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

Use the [development launcher](../infra/README.md#launcher-modes) for Neon or local PostgreSQL. The following commands show the manual host workflow with Compose PostgreSQL.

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

The API launch profile uses <http://localhost:5080>. `/health/live` reports process health and `/health/ready` checks applied migrations and runtime read access to the Identity tables. Use `/openapi/v1.json` in Development. Migrations and administrator provisioning are explicit operator commands.

For either database, use `ConnectionStrings__InventoryRuntime` or `DATABASE_URL` for the runtime role. Use `ConnectionStrings__InventoryMigrations` or `DATABASE_MIGRATION_URL` for the migrator. A populated canonical setting takes precedence over the matching alias. Blank settings are absent, and an invalid canonical value fails with a sanitized diagnostic. EF design-time tools read these settings from the environment. The migration command requires its own connection. See the [connection and TLS rules](../infra/README.md#connection-settings).

## Provision the first administrator

Apply migrations first. In a dedicated PowerShell 7 operator terminal, set the **runtime** connection and provide a unique synthetic staff username, display name, and strong temporary password. The connection prompt below works with either a native connection string or a PostgreSQL URL. Clear any higher-priority runtime setting in this terminal if using the URL alias.

```powershell
$env:DATABASE_URL = Read-Host 'Runtime database connection' -MaskInput
try {
    $env:Identity__Bootstrap__Username = Read-Host 'Synthetic staff username'
    $env:Identity__Bootstrap__DisplayName = Read-Host 'Display name'
    $env:Identity__Bootstrap__Password = Read-Host 'Temporary password' -MaskInput
    dotnet run --project backend/src/Inventory.Api --no-launch-profile -- --bootstrap-admin
} finally {
    Remove-Item Env:DATABASE_URL, Env:Identity__Bootstrap__Username, Env:Identity__Bootstrap__DisplayName, Env:Identity__Bootstrap__Password -ErrorAction SilentlyContinue
}
```

Identity requires at least 12 characters with upper- and lower-case letters, a digit, and a nonalphanumeric character. The command provisions one active account with only `SYSTEM_ADMIN`. It marks the account for mandatory password change and records its UUID and UTC provisioning time. A repeat for the same normalized username succeeds without changing the account. An existing username without a bootstrap record, another administrator grant, or a competing username causes refusal. Bootstrap accepts configuration through the operator environment and takes only the command flag. Keep operator passwords out of `.env` and command-line arguments.

IMS-007 will consume the active-account check and `must_change_password` flag for sign-in and the restricted password-change flow. IMS-008 owns effective permission mapping. Review the [identity decision](../docs/adr/004-identity-persistence.md).

## Author migrations

```sh
dotnet tool restore
dotnet ef migrations add MigrationName --project backend/src/Inventory.Infrastructure --startup-project backend/src/Inventory.Api --output-dir Persistence/Migrations
dotnet ef migrations script --idempotent --project backend/src/Inventory.Infrastructure --startup-project backend/src/Inventory.Api
```

Use the migrator connection and review the generated files and SQL before applying a change. The foundation migration creates `ims`, `identity`, and `control`. The Identity migration adds the framework tables, role seeds, provisioning marker, and explicit runtime grants in the same migration history. Schema changes use the migrator role. See [ADR-005](../docs/adr/005-same-origin-and-local-persistence.md) for database ownership and the pending business schema decisions.

## Tests and troubleshooting

```sh
dotnet build backend/Inventory.slnx --no-restore
dotnet test backend/tests/Inventory.UnitTests --no-build
dotnet test backend/tests/Inventory.IntegrationTests --no-build
```

Integration tests use ASP.NET Core's in-process host and Testcontainers. Check that Docker is running in Linux container mode if PostgreSQL tests fail to initialize. For a local readiness failure, check the Compose health status, database name, port, runtime password and migration command outcome. See the [infrastructure guide](../infra/README.md) for changes to an existing local volume.
