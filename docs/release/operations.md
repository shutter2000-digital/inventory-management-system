# IMS-042 staging and recovery runbook

**Status — engineering rehearsal only.** No hosting account, company subdomain, live credentials or backup destination has been approved here. See [Q-11](../requirements/company-validation.md#q-11--production-ownership-and-recovery), [ADR-005](../adr/005-same-origin-and-local-persistence.md) and the [verification record](../testing/verification-update.md).

## Candidate deployment

Management selects a company-owned cloud account and names a primary IT operator and deputy. Serve the compiled SPA and `/api/v1` on one HTTPS subdomain. Terminate TLS at one trusted proxy, replace incoming forwarded headers, set `Authentication__TrustedProxyAddress` to its address and restrict direct API access. Keep PostgreSQL private. Only application, migration and recovery hosts need database connectivity. Restrict readiness to the private service network.

Use the production environment, a persistent private key directory, and the protected certificate and password described in the [backend guide](../../backend/README.md). Escrow the key ring and certificate separately from the database. Test their recovery under operator supervision. Use a secrets manager for all account material. Never copy local `.env`, synthetic accounts, demo flags, test rate limits or the development proxy into production.

## Repeat the demonstration from a clean checkout

Use the reviewed commit and the [pinned prerequisites](../../README.md#prerequisites). Install Docker with Linux containers, PowerShell 7.3+ and the selected browser. These commands need no developer database.

```powershell
dotnet restore backend/Inventory.slnx --locked-mode
dotnet build backend/Inventory.slnx -c Release --no-restore
pnpm --dir frontend install --frozen-lockfile
pnpm --dir tests/e2e install --frozen-lockfile
node frontend/scripts/generate-api.mjs --check --no-build
pnpm --dir tests/e2e exec playwright install --only-shell chromium
pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Contract
pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Channel chrome
pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Channel msedge
```

Run one browser at a time in a checkout. The [harness](../../scripts/test-staff-ui.ps1) builds both images, creates a unique Compose project with fresh credentials, migrates explicitly and checks readiness. The contract run tests signed-out access and the generated authentication client. Staff runs provision separate synthetic roles. Each full staff run also checks four PostgreSQL evidence queries and saves their results under an ignored `private/ims-browser-*` directory. Playwright replaces its visual evidence on the next run. A focused `-Grep` run skips the full-dataset queries. Teardown removes only that project's volumes. HTTP on loopback exercises the same-origin application. HTTPS and the company device network need separate staging tests.

## Migration and rollback

1. Freeze writes, retain the previous artifacts and record the current migration head. Take and verify a protected backup. Rehearse the upgrade on a restored copy before cutover.
2. Create separate logins as in [the role setup](../../infra/postgres/init.sql). Run `dotnet Inventory.Api.dll --migrate` as a one-off operator job with only `ConnectionStrings__InventoryMigrations`. Record the applied migration IDs, elapsed time and any failures. Stop on a failed migration.
3. Launch the same release with only `ConnectionStrings__InventoryRuntime`. Verify private `/health/ready`, public liveness, HTTPS, a scoped login, a denied route and a sample ledger comparison. Use the [initial administrator procedure](../../backend/README.md#provision-the-first-administrator) only on an authorized fresh installation.
4. For a failure, keep writes paused. Revert the application only after proving compatibility with the resulting schema. Otherwise restore to an isolated replacement. Do not downgrade populated history or overwrite the source. Account for every operation accepted since the backup before switching traffic.

## Backup schedule for operator review

The [backup command](../../infra/postgres/backup.sh) runs a non-interactive custom-format dump, validates the archive catalogue and finishes a SHA-256 manifest in a unique private directory. A missing manifest means incomplete. Keep the manifest and dump together in an encrypted, access-controlled, versioned off-host store. Protect against replacement of both files with separate storage permissions and immutable versions. Monitor successful off-host completion as well as local exit status.

The example [service](../../infra/postgres/ims-backup.service) and [timer](../../infra/postgres/ims-backup.timer) target a Linux backup worker at 00:00 and 12:00 UTC. They have **not been installed or enabled**. The second daily run leaves room for a failed attempt before the 24-hour objective.

- Prepare the unprivileged OS account, PostgreSQL 18 clients, script path and a private encrypted mount at `/srv/ims-backups`. Require the expected mount before writing. Use a dedicated database login with read access to all required schemas, tables and sequences. Verify the restored roles and grants. Never grant the application migration rights.
- Configure the protected `/etc/ims/backup.env` with `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, `PGPASSFILE`, `PGSSLMODE=verify-full` and `PGSSLROOTCERT`. Keep the password file readable only by the worker. Do not log connection strings. Test backup and restore on approved staging before enabling the timer.
- Alert IT on any failure, incomplete manifest, missing off-host copy, or age above 13 hours. Escalate to the deputy and management before 24 hours. Record the last **recoverable** snapshot time, failures, retries and evidence of a successful isolated restore.
- Agree backup rotation and protected copies with Management. The proposed 5–7 year record policy is still open for operational history, audit, identity and operation receipts. It does not authorize deleting records or recycling operation keys.

## Restore drill and incident procedure

1. Record the incident start in UTC and stop new writes. Select the latest verified pre-incident snapshot. Measure recovery point age from **backup start** to incident. Report separately any missing operations after that point. Start the recovery clock at incident declaration.
2. Prepare a new, isolated PostgreSQL cluster with compatible version, required roles and an empty target owned by the migrator. Deny public connect and restrict runtime rights. Verify host and database identity independently. Keep outbound integrations disabled.
3. In a protected copy of the selected directory run `sha256sum --check SHA256SUMS`, then `pg_restore --list inventory.dump`. With an authorized restore operator and a separately configured **empty target**, run `pg_restore --exit-on-error --single-transaction --dbname="$RESTORE_DATABASE" inventory.dump`. Preserve ownership, triggers and grants. Discard a failed target and investigate before retrying.
4. Verify migration head, runtime privileges and readiness before allowing staff access. Reconcile signed movement sums to on hand, remaining reservations to allocation minus release and consumption, and available to their difference. Verify pending versus zero opening. Check original evidence and independent decisions, scoped operation lookup and approved same-key replay against the restored audit. Use synthetic replay in the drill only.
5. Reconcile the missing interval with signed source documents and the original actors. Hold unresolved outcomes. Do not blindly resubmit or generate substitute keys. Review session revocation, account changes and recovery credentials since the snapshot before reopening access. Record the time of successful checks, the agreed 4–8 business-hour target, measured elapsed time, variance, decision maker and switchback plan. Require authorization before redirecting traffic.

For the automated synthetic check, run the following after the Release build.

```powershell
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build --filter FullyQualifiedName~BackupRestoreTests --logger "console;verbosity=detailed"
```

The [test](../../backend/tests/Inventory.IntegrationTests/BackupRestoreTests.cs) runs the backup command inside a disposable source container and transfers the dump and manifest to a second empty container. It checks a real API sign-in with fresh application keys, readiness, audit, ledger, reservation, denial and replay. It deliberately posts another receipt after backup to prove the recovery boundary. It does not measure cloud transfer, encrypted key recovery, business continuity or operator response.
