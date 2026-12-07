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

The API launch profile uses <http://localhost:5080>. `/health/live` reports process health. `/health/ready` checks applied migrations and required runtime privileges for identity, catalogue and transaction receipts. Use `/openapi/v1.json` in Development. Migrations and administrator provisioning are explicit operator commands.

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

On first sign-in, obtain a CSRF token, submit the temporary credentials, obtain a new CSRF token, and change the password. Sign in again with the new password. The temporary session can only load its own summary, get a CSRF token, change its password, or sign out. [Identity decision](../docs/adr/004-identity-persistence.md)

## Staff authentication

Use the same origin and a client cookie jar. Response DTOs, status codes and CSRF transitions are defined in the [API contract](../docs/architecture/api-design.md#3-authentication-and-authorization). Keep request tokens in memory and send `X-CSRF-Token` on login, logout and password change. Fetch a fresh token after each successful identity transition. If a credential request has an uncertain outcome, check the current session before deciding whether to try again.

Configuration uses the `Authentication` section. Environment variables use the prefix `Authentication__`. Defaults are engineering settings for review.

| Setting | Default or purpose |
| --- | --- |
| `IdleTimeout` | `00:30:00` |
| `AbsoluteLifetime` | `12:00:00` |
| `LastSeenInterval` | `00:01:00`, less than idle timeout |
| `LockoutDuration` | `00:15:00` |
| `MaxFailedAccessAttempts` | `5` |
| `SignInWindow` | `00:01:00` |
| `IpSignInLimit` | `60` per window |
| `AccountSignInLimit` | `15` per normalized username per window |
| `TrustedProxyAddress` | Optional address of one explicitly trusted forwarding proxy |
| `DataProtectionKeyPath` | Absolute private directory. Local profiles default to the service user's application-data directory. |
| `DataProtectionCertificatePath` | Production RSA PFX file with private key, provisioned outside the repository |
| `DataProtectionCertificatePassword` | PFX secret supplied through protected deployment configuration if required |

Production requires HTTPS and the protected key configuration at startup. Restrict key directory and certificate access to the API service identity. Configure a trusted proxy only if it overwrites incoming forwarded values and the API is reachable solely through the approved deployment path. Leave `ASPNETCORE_FORWARDEDHEADERS_ENABLED` disabled. Rate limits are bounded in-process partitions. Windows and Linux developers use the same limit rules, while a shared proxy without trusted forwarding shares the IP budget. For scaled deployments, review a shared edge limit and key storage with the company owner.

The session summary contains the sorted, distinct union of current predefined role grants. A mandatory-password-change session reports an empty permission collection. The generated contract describes these fields, and the shared client validates the response. Login and password change use strict request DTOs. IMS-010 owns the login page and protected navigation. Recovery completion follows a reviewed IMS-032 token contract. [Session and key policy](../docs/adr/010-staff-authentication.md)

## Maintain the HTTP contract

1. Define explicit request and response DTOs. Use `DecimalString`, `RevisionString`, `TransportDates` and `ListQuery` where applicable. Enable unknown-field rejection on writable DTOs.
2. Map the authorized operation under its `/api/v1` capability group. Add a distinct `WithName`, a feature tag, request and success metadata, and `ProducesApiProblems` for its failures.
3. Declare permissions with the shared policy helpers. OpenAPI derives cookie and CSRF requirements from the registration and HTTP method. Attach `IdempotentOperationContract` after the endpoint enforces the IMS-014 kernel.
4. Test the DTO, authorization, failures and response shape in the HTTP fixture.
5. Run the generator. It updates both OpenAPI and the TypeScript types and validators.
6. Bind the generated operation through the shared frontend transport. Run the contract check and commit the backend change and both artifacts together.

`GetStaffSession` illustrates this pattern. Its existing GET route names the self-service policy, records the password-change allowance, returns `SessionDto` and declares Problem Details responses. The generated client binding validates the result of `getCurrentSession()` before returning it.

```sh
pnpm --dir frontend install --frozen-lockfile
node frontend/scripts/generate-api.mjs
node frontend/scripts/generate-api.mjs --check
```

On Windows, `.\scripts\generate-api.ps1` and `.\scripts\generate-api.ps1 -Check` wrap these commands. Both commands export through the in-memory ASP.NET Core host. CI passes `--no-build` after its locked Release build. [Generated OpenAPI](../docs/architecture/openapi.json) · [ADR-012](../docs/adr/012-api-contract-generation.md)

## Protect application operations

Declare every business route's permission requirements. The default and fallback policies deny a matched endpoint without a permission declaration. Use `RequirePermissions` for AND, `RequireAnyPermission` for explicit alternatives or `PermissionPolicies.For` for a named policy. Unsafe requests to registered endpoints require the antiforgery header after authorization and before body binding.

A material lookup route uses the same permission constant as its application query.

```csharp
materials.MapGet("/lookup", LookupMaterialAsync)
    .RequirePermissions(PermissionKeys.MaterialsRead);
```

In the query handler, inspect the current actor from injected `StaffAuthorization`. Use the read scope to filter both search and direct lookup. Project the restricted DTO from the filtered query.

```csharp
var decision = authorization.RequireAll(PermissionKeys.MaterialsRead);
if (decision != AccessDecision.Allowed)
{
    return AuthorizationProblems.Denied(decision);
}
var scope = InventoryReadVisibility.Materials(authorization.Actor);
return await ReadMaterialProjectionAsync(code, scope, cancellationToken);
```

Catalogue writes use `IBusinessOperations` to start the READ COMMITTED transaction, revalidate the actor and response scope, and claim the operation key. Commands lock the affected rows and validate domain invariants before committing the outcome, audit and write together. Use `IndependentApproval.Check` with the persisted requester or preparer when adding approval workflows. Use `IAuthorizationDenialAudit` for meaningful application denials after rolling back the mutation. An undisclosed resource maps to `resource.notFound`.

`AccountSecurityChanges.ChangeAsync` provides the transaction for changes to roles and active status. It coordinates with bootstrap, locks actor and target in UUID order, revalidates authority, compares the optional expected version, checks self-change and last-admin rules, increments authorization version and revokes sessions with the security audit record and reason. The IMS-032 account write API uses it. A trusted `IBusinessRoleGrantApprovalSource` still needs review before it is registered. An evidence reference from a request only identifies a record for that provider to verify. Until a trusted provider is configured, business-role grants fail closed.

See the [authorization ADR](../docs/adr/011-authorization-foundation.md) for concurrency and operating decisions and the [canonical permission matrix](../docs/requirements/roles-and-permissions.md#4-permission-catalogue-and-role-matrix) for the proposed grants.

## Read business and security audit (IMS-036)

`GET /api/v1/audit/business` requires `audit.business.read` and `GET /api/v1/audit/security` requires `audit.security.read`, at the endpoint and in the handler. Neither permission grants the other resource. The runtime reads the scope views `control.business_audit_events` and `control.security_audit_events` and remains insert-only on `control.audit_events`. `AuditRedaction` withholds credential, session, recovery and contact values, and lists each one in `redactions` without returning it. Security details are limited to the reviewed account-authorization shape. Business audit writes are unchanged and still commit with their operation. [Decision and limits](../docs/adr/025-audit-read-api.md)

```powershell
dotnet test backend/tests/Inventory.UnitTests -c Release --filter 'FullyQualifiedName~AuditRedactionTests'
dotnet test backend/tests/Inventory.IntegrationTests -c Release --filter 'FullyQualifiedName~AuditReadsTests|FullyQualifiedName~AuditAnonymousTests|FullyQualifiedName~PostgreSqlMigrationTests|FullyQualifiedName~OpenApiContractTests'
```

The integration suite needs Docker. It covers separate permissions for each resource across all bundles and anonymous callers, same-commit stock receipt evidence, synthetic sensitive values planted through the migration owner, the security allowlist, newest-first paging, exact filters, half-open time ranges, rejected queries and refused mutation methods. The migration test checks view SELECT, hidden scope and receipt columns, and denied insert, update and delete through the views. The interim Management-only business audit grant (Q-03f) and the redaction denylist await company review.

## Staff account administration (IMS-032)

`GET /api/v1/users` and `GET /api/v1/users/{id}` require `users.read` at the endpoint and handler. `GET /api/v1/roles` requires `users.read` or `users.roles.assign`. They reuse current session validation, the existing Identity tables and persisted Gate 1 role bundles. User queries project only administrative fields; no credential, contact or recovery data is returned. The API design documents paging, literal search, ordering, filters, errors and the string authorization version.

`POST /api/v1/users` (`users.create`), `POST /api/v1/users/{id}/set-status` (`users.status.manage`) and `PUT /api/v1/users/{id}/roles` (`users.roles.assign`) require CSRF and a reason, which the security audit records. Creation makes an inactive account with no roles and no credential, plus an optional recovery email, so it cannot sign in until a setup link is used. Status and role writes require `expectedVersion` and return `409 resource.staleVersion` instead of replaying. Privilege rules return `403 users.privilegeChangeDenied` with an actionable detail. Business-role grants fail closed until a reviewed approval source is configured. [ADR-027](../docs/adr/027-account-administration-writes.md)

### Emailed password links (proposed, off by default)

`PUT /api/v1/users/{id}/email` and `POST /api/v1/users/{id}/password-reset` require `users.password.reset`. `POST /api/v1/auth/complete-recovery` is public, CSRF-protected and rate-limited. A link carries a 256-bit secret in its URL fragment and works once; only its hash is stored in `identity.recovery_tokens`. Setting the password revokes every session. Configure `Identity:Recovery` (`Enabled`, `PublicBaseUrl`, `FromAddress`, `SmtpHost`/`SmtpPort`/`SmtpStartTls`/`SmtpUsername`/`SmtpPassword`, or `PickupDirectory` for local development only) through environment variables such as `Identity__Recovery__Enabled`. Never commit SMTP credentials. Startup fails if the feature is enabled with incomplete settings. While it is off, issuing returns `503 recovery.unavailable` and completion returns `404`. Tests use an in-memory sender and never send real email. [ADR-028](../docs/adr/028-emailed-password-links.md)

This is not the whole of [IMS-032 #32](https://github.com/shutter2000-digital/inventory-management-system/issues/32). Recovery delivery and business-role evidence await company decisions. No migration, dependency or new role is included. Do not use the role catalogue as approval to provision the company Storekeeper/Supervisor roles.

Verify with synthetic data on disposable PostgreSQL (Docker in Linux container mode); the fixture never uses `.env` or a live Neon database:

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet build backend/Inventory.slnx -c Release --no-restore
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~StaffAccountReadsTests|FullyQualifiedName~StaffAccountWritesTests|FullyQualifiedName~StaffAccountAnonymousTests|FullyQualifiedName~AuthenticationTests|FullyQualifiedName~AuthorizationPolicyTests|FullyQualifiedName~AccountSecurityTests|FullyQualifiedName~OpenApiContractTests'
node frontend/scripts/generate-api.mjs --check --no-build
```

The account-read suite covers safe fields, inactive-account visibility, literal wildcard search, deterministic pagination, exact version strings, current grant changes, mandatory password change, all non-admin bundles, either role-catalogue permission, malformed requests and missing accounts. The account-write suite covers credential-less inactive creation and its audit reason, refused sign-in, case-insensitive duplicate usernames, rejected and unsupported fields, session revocation on deactivation, stale retries, each privilege refusal with its detail, all non-admin bundles, missing CSRF, malformed IDs and unknown accounts. IMS-032 remains incomplete until its remaining acceptance criteria and human review are satisfied.

## Verify the catalogue with synthetic data

Run the catalogue integration tests from the repository root with Docker in Linux container mode. The fixture creates disposable PostgreSQL, synthetic staff, categories, units and materials for each scenario. It exercises the HTTP API with the runtime role and checks persisted effects using the disposable migrator.

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-restore --filter 'FullyQualifiedName~CatalogueTests|FullyQualifiedName~PostgreSqlMigrationTests'
```

For interactive API work, use a dedicated local database and a synthetic Factory Manager or Management Approver fixture. The bootstrap administrator starts with System Administrator permissions and cannot create catalogue records. Obtain a CSRF token, sign in, then renew the token. Create a category and a unit, then use their response IDs when creating a material. Supply a fresh UUID `Idempotency-Key` for each deliberate write, the current CSRF token, and the resource's string revision for updates and archives. Retry an uncertain result with the original key and unchanged payload. A material still requires approved opening before it can represent available stock. [Catalogue HTTP contract](../docs/architecture/api-design.md#5-catalogue-suppliers-and-stock-reads) · [Catalogue transactions ADR](../docs/adr/014-catalogue-transactions.md)

## Verify suppliers with synthetic data

Run the supplier and migration tests from the repository root with Docker in Linux container mode. They create disposable PostgreSQL databases and synthetic staff accounts.

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-restore --filter 'FullyQualifiedName~Supplier|FullyQualifiedName~PostgreSqlMigrationTests'
```

For an interactive check, apply the migrations to a dedicated local database. Use a synthetic Factory Manager or Management Approver to create a supplier, update it with its current string revision, and archive it with a reason. Use separate operation keys for those actions. Read the result as Staff Viewer to verify the restricted fields. Recover an uncertain operation through `GET /api/v1/operations/{clientOperationId}` using the original actor or retry the unchanged request with the original key. Keep archived suppliers available in historical reads.

Verified receipts use `ISupplierCatalogue.LockSupplierAsync` after position, material, category and unit locks. The receipt suite checks both outcomes when a receipt competes with supplier archive. [Supplier HTTP contract](../docs/architecture/api-design.md#5-catalogue-suppliers-and-stock-reads) · [Supplier catalogue ADR](../docs/adr/017-supplier-catalogue-scope.md)

## Join the transaction kernel

Register the feature's stable action with its permission, response scope and primary recovery reference. Normalize input to a typed payload before passing it to `IBusinessOperations.ExecuteAsync`. Preserve supplied decimal scale for validation. Keep dynamic defaults such as the effective date null until a newly claimed operation executes. Derive the actor and timestamps from the supplied `BusinessTransaction`.

Determine the complete affected set within each attempt. For physical stock, call `IStockWriter.LockAsync` once with the material set. Read dependent records in database-design order and validate the command again using the locked state. Command code may read before locking with a no-tracking projection. Return `BusinessResult<T>.ResourcesChanged()` if discovery changes the set. The whole attempt rolls back and the executor recomputes it with the original key.

```csharp
return await operations.ExecuteAsync(operation, validatedPayload, async (transaction, ct) =>
{
    var lockPlan = new StockLockPlan(draft.Lines.Select(line => line.MaterialId));
    var locked = await stock.LockAsync(lockPlan, ct);
    if (locked.Failure is { } lockFailure)
        return BusinessResult<StagedPosting>.Reject(lockFailure);

    // Validate feature-specific rules and source records while holding the locks.
    var stage = stock.StagePhysical(transaction, draft);
    if (stage.RecomputeResources)
        return BusinessResult<StagedPosting>.ResourcesChanged();
    if (stage.Failure is { } rejected)
        return BusinessResult<StagedPosting>.Reject(rejected);

    var posting = stage.Posting!;
    var audit = new BusinessAudit("stock_posting", posting.PostingId,
        posting.Positions.Select(position => position.Before),
        posting.Positions.Select(position => position.After));
    return BusinessResult<StagedPosting>.Change(posting, audit);
}, cancellationToken);
```

All participants stage changes through the shared context. The executor persists the audit and receipt, then commits. Keep captured mutable state local to the attempt and keep external side effects outside retryable work. A future administrative operation must integrate the security coordination and account locks before invoking business locks. Preserve the independent actor guard for approved operations.

Project internal results into feature-specific HTTP DTOs. Use the existing decimal-string and revision-string types at the transport boundary.

Manual opening uses the shared locks and a separate opening transition in the stock planner. Verified receipts use the ordinary transition from the approved opening balance. Job-backed features must add the job lock phase before positions and durable reservation events before enabling reserved quantity writes. [Transaction kernel ADR](../docs/adr/015-stock-transaction-kernel.md) · [Database lock order](../docs/architecture/database-design.md#9-transaction-protocol-concurrency-and-idempotency)

## Verify manual opening with synthetic stock

Run from the repository root with Docker in Linux container mode. These tests create disposable PostgreSQL databases and separate preparer and approver accounts.

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-restore --filter 'FullyQualifiedName~Opening|FullyQualifiedName~PostgreSqlMigrationTests'
```

For manual API verification, use a synthetic Factory Manager to create and submit the batch and a distinct Management Approver to decide it. Send the current batch revision and a deliberate operation UUID with each write. Approve with the reason and sign-off reference. A positive opening creates a linked movement. An approved zero creates establishment evidence with no movement. Recover an uncertain result with the original key through the operation status route or an unchanged authorized retry. IMS-017 owns the opening screens. [Opening API](../docs/architecture/api-design.md#9-opening-stock-and-optional-imports-uc-12) · [Manual opening ADR](../docs/adr/016-manual-opening-establishment.md)

## Verify receipt posting and stock reads

Run from the repository root with the .NET SDK and Docker in Linux container mode. The suite provisions disposable PostgreSQL with separate runtime and migrator roles and prepares synthetic stock through the opening approval API.

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-restore --filter 'FullyQualifiedName~StockReceipt|FullyQualifiedName~PostgreSqlMigrationTests'
```

For an interactive check, migrate the dedicated local database with `pwsh -File scripts/dev.ps1 -Mode Host -Database Local -Migrate`. Use a synthetic Factory Manager and a distinct Management Approver to establish opening, then sign in as a manager and renew CSRF. Post `/api/v1/stock/receipts` with a deliberate operation UUID, a delivery reference and approved material quantities as strings. Link an active supplier or include the exception explanation in `notes`. Read the returned posting and current balances, then repeat with the same key and payload to verify replay. If a reply is lost, check the operation-status route first. [Receipt API](../docs/architecture/api-design.md#verified-receipts) · [Receipt and visibility ADR](../docs/adr/018-stock-receipt-evidence-and-visibility.md)

## Job draft foundation

Use the [job HTTP contract](../docs/architecture/api-design.md#7-jobs-and-allocation-uc-02-uc-10-uc-11) for draft creation, bounded reads, one historical revision and requirement edits. Use synthetic job references, titles and exact decimal quantities. A draft POST may have an empty requirements array. PUT supplies the current job and line version, or explicit null to add a material, plus a reason. Staff Viewer is a standard reader. Management and Factory Manager can create/edit with the corresponding read scope. Shared operation receipts and audit commit with every new snapshot. Read current detail separately from a historical replay.

The IMS-019 migration adds only job and requirement snapshot tables. Use the existing isolated PostgreSQL tests to verify archive/unit rules, act on actual locks, and verify the staged writes and pending/committed receipt boundary. Pending opening is visible in planning and must be established before future allocation. The shared writer locks jobs before positions. See the [ADR and IMS-020 handoff](../docs/adr/019-job-draft-revisions.md) for pointer, grant, activation and reservation rules.

## Durable stock reservations, runtime activation and source-aware issues (IMS-020 / IMS-021 / ADR-022)

IMS-020 adds `ims.reservations` and `ims.reservation_events`, wired through `IBusinessOperations` and `IStockWriter.StageReservations`. Runtime routes cover read-only draft allocation previews (`GET /api/v1/jobs/{id}/allocation-plan`), bounded reservation and event reads (`GET /api/v1/jobs/{id}/reservations`, `GET /api/v1/jobs/{id}/reservations/{reservationId}/events`), exact active-job allocation (`POST /api/v1/jobs/{id}/reservations`), explicit release (`POST /api/v1/jobs/{id}/reservations/release`), and atomic two-job reallocation (`POST /api/v1/jobs/reservations/reallocate`). Separate release and reserve return stock to general availability between requests and are not an atomic transfer.

Following project-owner confirmation of Q-04 (`Q04-D1`–`D4`) and Q-05 (`Q05-D1`–`D6`), `JobActivationCommands` (`POST /api/v1/jobs/{id}/activate`, `jobs.activate` + `jobs.reserve` + `jobs.read`) promotes the former internal activation candidate into production DI under narrow `ims_runtime` grants (`UPDATE (status, original_approved_revision, current_approved_revision)` on `ims.jobs` and `INSERT (approved_by, approved_at, sign_off_reference)` on `ims.job_requirement_revisions`), strictly guarded by `protect_job_identity`, `check_job_revision_claim`, `check_reservation_event_claim` and `require_valid_job_activation`. Activation enforces authenticated digital BOM sign-off (self-prepared draft approval allowed per `Q04-D2`; optional external `signOffReference` per `Q04-D3`; required operational audit `reason`), automatic maximum initial allocation (`min(required, available)` per `Q05-D2`, rejecting deliberate under-allocation with `409 job.staleAllocationPlan` and DB trigger `23514`), zero-allocation reservation omission (`Q05-D3`), and strict `expectedStockVersion` checking. [Confirmed activation ADR](../docs/adr/022-confirmed-job-activation-and-sign-off.md)

IMS-021 adds `POST /api/v1/stock/issues` (`PostStockIssue`, `201 Created`, `Location: /api/v1/stock/postings/{postingId}`) wired through `IStockWriter.StageIssue` (while `IStockWriter.StagePhysical` keeps rejecting job-bearing lock plans). It supports mutually exclusive `reserved`, `unreservedJob` and `unreservedNonJob` lines plus explicit mixed lines in one atomic transaction, advancing `physical_version` and `version` once per affected material. Reservation consumption emits immutable `consumed` events linked via `issue_movement_id` (`compensating_restore` and `compensating_release` remain disabled). Authoritative `effectiveNetIssued` (committed job issues less reusable returns) drives demand capacity `U = max(0, Q - I - S)` and reservation reads (`consumedTotal`, `consumedQuantity`). Movement history supports `GET /api/v1/stock/movements?jobId=...` (`403` without `jobs.read`), and movement/posting reads, replay and operation recovery strictly enforce live `jobs.read` redaction/denial on job-bearing records. [Stock issues ADR](../docs/adr/021-source-aware-stock-issues.md)

### Verified reusable returns (IMS-022)

`POST /api/v1/stock/returns` creates positive physical movements and immutable dispositions against original issue IDs. `GET /api/v1/stock/issues/{movementId}/dispositions` provides live source capacity and paged history. `ims.effective_net_issued` supplies job demand calculations and reconciliation. Archived sources are referred to the Factory Manager. Use the isolated tests to verify locks, rollback, exact quantities, authorization and populated migration behavior. [Reusable returns ADR](../docs/adr/023-reusable-returns-and-issue-dispositions.md)

Controlled waste and write-off remain in the Q-06 and IMS-028 scope.

### Job readiness and normal closure (IMS-023)

`GetJobReadiness` reads approved and original quantities, issues, returns, remaining commitments and closure evidence under one database snapshot. `CompleteJob` records authenticated handover and material reconciliation. `CancelJob` supports Draft or Active jobs with all issued material reconciled. Pass the reviewed job version, approved revision where applicable, and readiness token. Both actions commit the immutable decision, release events, stock projection, audit and receipt together. [Closure ADR](../docs/adr/024-job-readiness-and-normal-closure.md)

```sh
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-restore --filter 'FullyQualifiedName~JobClosure|FullyQualifiedName~JobReservation|FullyQualifiedName~JobActivation|FullyQualifiedName~StockIssue|FullyQualifiedName~StockReturn|FullyQualifiedName~PostgreSqlMigrationTests'
```

### Physical counts and independent adjustments (IMS-027)

`POST /api/v1/stock/counts` saves an immutable observation against a reviewed physical version. `POST /api/v1/stock/adjustments` derives the discrepancy from a count. A distinct authorized reviewer approves or rejects the pending request. Approval rechecks the current physical version and reservations and commits one signed `adjustment` movement, its posting, decision, audit and operation receipt in one transaction. List and detail endpoints expose count and decision history. [Stock reconciliation ADR](../docs/adr/026-stock-counts-and-independent-adjustments.md) · [API contract](../docs/architecture/api-design.md#8-counts-adjustment-and-correction-uc-05-uc-13)

```sh
dotnet test backend/tests/Inventory.IntegrationTests -c Release --filter 'FullyQualifiedName~StockReconciliation|FullyQualifiedName~PostgreSqlMigrationTests|FullyQualifiedName~CatalogueTests'
```

## Author migrations

```sh
dotnet tool restore
dotnet ef migrations add MigrationName --project backend/src/Inventory.Infrastructure --startup-project backend/src/Inventory.Api --output-dir Persistence/Migrations
dotnet ef migrations script --idempotent --project backend/src/Inventory.Infrastructure --startup-project backend/src/Inventory.Api
dotnet ef migrations has-pending-model-changes --project backend/src/Inventory.Infrastructure --startup-project backend/src/Inventory.Api
```

Use the migrator connection and review the generated files and SQL before applying a change. IMS-008 adds the permission catalogue and role mappings, and extends the security audit table with correlation and account-change evidence. Runtime can read the two authorization tables, and can remove account memberships through the guarded transition. Bundle changes use reviewed migrations. See [ADR-005](../docs/adr/005-same-origin-and-local-persistence.md) for database ownership and the pending business schema decisions.

## Tests and troubleshooting

```sh
dotnet build backend/Inventory.slnx --no-restore
dotnet test backend/tests/Inventory.UnitTests --no-build
dotnet test backend/tests/Inventory.IntegrationTests --no-build
```

Integration tests use ASP.NET Core's in-process host and Testcontainers. Check that Docker is running in Linux container mode if PostgreSQL tests fail to initialize. For a local readiness failure, check the Compose health status, database name, port, runtime password and migration command outcome. See the [infrastructure guide](../infra/README.md) for changes to an existing local volume.

The same-origin CI suite reconciles tagged job fulfillment and operation evidence in a read-only PostgreSQL transaction before the disposable UI database is removed. It complements the backend concurrency, rollback and migration suites. [Gate 2 verification](../docs/testing/gate-2.md)
