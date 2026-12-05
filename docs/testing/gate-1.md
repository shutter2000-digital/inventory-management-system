# IMS-018 — Gate 1 verification

This guide covers the synthetic opening-to-receipt workflow for [IMS-018](https://github.com/shutter2000-digital/inventory-management-system/issues/18).

## Baseline and verification scope

The isolated checkout starts at `dd5ce80e1d460e277a1e67a46ee68bca42a16287`, confirmed as remote `dev`. The [post-merge workflow](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47497537921) passed all three jobs on that commit.

| Requirement | Expected Gate 1 behavior | Evidence in the merged baseline | Verification in IMS-018 | Result and limits |
| --- | --- | --- | --- | --- |
| WF-08, AT-09 | A named preparer records source and observation, then an independent approver establishes each line once. A verified zero gets establishment evidence and projection revision 1. | `OpeningWorkflowTests`, `OpeningIntegrityTests`, and `inventory.spec.ts` cover mixed and all-zero approval, rejection, and pending opening. | Follow the same browser-created materials through approval and receipt, and reconcile their database rows. | Passed for manual opening. The positive and explicit-zero rows shared an approval receipt. AT-09 import and export scenarios belong to their own issues. |
| AT-02 | Reject invalid quantity syntax, range or scale and invalid receipt evidence. Preserve the entire previous state on rejection. | `StockReceiptTests.InvalidReceiptsRollBackAndLeaveTheirOperationKeysUnresolved`, material quantity tests, and the inventory browser test cover API and client validation. | Link the browser field error to a real server response and verify the unchanged projection, history and receipt state. | Passed. The API returned `quantity.precision` for `lines[1].quantity`. The editor kept the submitted draft and the failed key remained unresolved. |
| AT-03, FR-STK-08 | Commit each accepted actor/key once. Roll back every effect on failure and serialize relevant contention. | `StockReceiptTests`, `StockReceiptConcurrencyTests`, `OpeningConcurrencyTests`, `OpeningIntegrityTests`, and `TransactionKernelTests`. | Repeat database contention and rollback tests. Compare the replayed browser receipt with its first result and subsequent balance reads. | Passed for Gate 1. The SQL found one receipt header and three ordered receipt movements. AT-03’s concurrent job issue case belongs to Gate 2. |
| AT-06 | Current permissions govern UI, direct API and replay. Actors cannot approve their own opening. Operational Viewer sees only the active-code availability projection. | `AuthorizationPolicyTests`, `AuthenticationTests`, `StockReceiptTests`, `OpeningWorkflowTests`, and browser auth, catalogue and inventory suites. | Check direct authenticated denial, redacted API fields, and account transitions in the walkthrough. | Passed for the synthetic grants. Staff assignments and viewer disclosure await company validation. |
| NFR-07 | The pinned toolchain, locked builds, contract generation, migrations and same-origin stack work from a clean checkout. | `ci.yaml`, the setup guides and `PostgreSqlMigrationTests`. | Build fresh containers, run clean and populated upgrades, execute all suites and retain the actual command results. | Local locked builds and same-origin app/browser verification ran against a fresh database. See the Compose results below. |
| NFR-09, BR-15, API-D02 | Lost responses stay uncertain until an authorized lookup or an identical retry confirms the result. Replay returns the original commit. | `StockReceiptTests`, `TransactionKernelTests`, frontend operation tests, and the existing lost-response browser scenario. | Exercise browser navigation, reload and account switching while unresolved, and recover a real opening decision with its original key. | Passed for receipt and opening. Post-commit recovery preserved the original operation and exact effects. Production receipt retention and reconciliation ownership remain open. |
| FR-AUD-01/02 | Attributable business evidence and its operation receipt commit together. Ordinary runtime access cannot revise committed history. | `PostgreSqlMigrationTests`, the catalogue and supplier persistence tests, and the opening and receipt failure-stage tests. | Reconcile browser-generated rows using read-only SQL. Review field allowlists, row privileges and rollback evidence. | Passed for persistence. SQL tied the business actions to committed receipts and confirmed the supplier email was absent from the audit snapshot. IMS-036 owns authorized audit retrieval and retention. |

The browser suite already drives staff sign-in, catalogue management, opening review and receipts against the same-origin API and PostgreSQL. Its catalogue and inventory scenarios start with different materials. Migration, commit-stage failure and lock-contention assertions run against PostgreSQL Testcontainers. The verification changes tie the catalogue, opening and receipt steps together and query the persisted evidence for those same records.

## Issue evidence

[IMS-005](https://github.com/shutter2000-digital/inventory-management-system/issues/5) and [IMS-010](https://github.com/shutter2000-digital/inventory-management-system/issues/10) are closed, as are foundation issues IMS-002–009. [IMS-017](https://github.com/shutter2000-digital/inventory-management-system/issues/17) is merged and open. [IMS-001](https://github.com/shutter2000-digital/inventory-management-system/issues/1) is open with its company decisions unrecorded.

| Issue | Merged work | Acceptance evidence to carry back to the issue |
| --- | --- | --- |
| IMS-010 | [PR 52](https://github.com/shutter2000-digital/inventory-management-system/pull/52) | Cookie and CSRF lifecycle, password-change restriction, scope changes and route guards. |
| IMS-011 | [PR 53](https://github.com/shutter2000-digital/inventory-management-system/pull/53) | Exact precision, pending material position and the associated audit and operation receipt. |
| IMS-014 | [PR 54](https://github.com/shutter2000-digital/inventory-management-system/pull/54) | Physical transaction, locking, rollback, replay and audit evidence. The persistent reservation-event and job-lock phases remain deferred. |
| IMS-015 | [PR 55](https://github.com/shutter2000-digital/inventory-management-system/pull/55) | Independent mixed and all-zero opening, rejection, revisions and approval rollback. |
| IMS-012 | [PR 56](https://github.com/shutter2000-digital/inventory-management-system/pull/56) | Supplier scope, audit sanitization, archive coordination and historical references. |
| IMS-013 | [PR 57](https://github.com/shutter2000-digital/inventory-management-system/pull/57) | Real catalogue UI, form validation, proper role projections and operation recovery. |
| IMS-016 | [PR 58](https://github.com/shutter2000-digital/inventory-management-system/pull/58) | Exact multi-line receipts, source visibility, stable history, concurrency and original-result replay. |
| IMS-017 | [PR 59](https://github.com/shutter2000-digital/inventory-management-system/pull/59) | Real opening-to-receipt browser flow, role-specific balances, history and uncertain outcome handling. |

The GitHub review submissions on PRs 52–59 are automated review comments. Independent human approval remains pending on the recorded evidence. Issues 11–18 remain open.

## Verification record — 5 December 2026

Verification changes are in `245646d71819f8a4c786d2d87e010d7f7b81efd7` and `39edd064bd0381efe2589ee382be4f2e7f70043a`. All three jobs passed on the implementation and test commit, including the standard Compose smoke. The PR records the exact final head and its workflow. [IMS-018 PR](https://github.com/shutter2000-digital/inventory-management-system/pull/60) · [Verification workflow](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47528329152)

Local verification used Windows x64 with Docker Linux containers, Docker Engine 29.5.2, Compose 5.1.3, PostgreSQL 18.7 (Debian 18.7-1.pgdg12+5), and psql 18.1. The clean checkout restored to fresh NuGet and pnpm stores, used .NET SDK 10.0.404, Node 24.23.0 and pnpm 11.9.0, and installed Playwright 1.65.1 with Chromium Headless Shell 159.0.8154.6. No existing development database or app image supplied workflow evidence.

| Verification | Merged baseline | IMS-018 |
| --- | --- | --- |
| Locked .NET restore and Release build | Passed, 0 warnings and 0 errors | Backend sources and locks identical. Both full test suites reran. |
| Backend unit | 62 passed | 62 passed |
| Real PostgreSQL integration | 191 passed | 191 passed |
| Contention, rollback and migration selection | Included above | 68 passed on each of two runs, a subset of the integration suite |
| Frozen frontend and Playwright dependencies | Passed | Lockfiles identical |
| ESLint, TypeScript and production frontend build | Passed | Passed |
| Vitest | 86 passed | 87 passed |
| Browser smoke, generated auth contract and staff UI | 1 + 1 + 8 passed | 1 + 1 + 8 passed, with the opening-to-receipt scenarios extended |
| OpenAPI and generated artifacts | Drift check passed | Regenerated Zod validators and verified content and file inventory. The OpenAPI JSON was identical. |
| EF model and migration SQL | Clean and earlier populated baselines covered by the PostgreSQL suite | No pending model changes. Explicit local migration and both applications of the generated idempotent SQL succeeded. PostgreSQL reported nine applied migrations. |
| Compose configuration, PowerShell launcher, workflow lint and Git diff | Compose configuration passed | Launcher passed directly with `-VerifyCompose`. actionlint 1.7.12 and Git diff checks passed. |

The full local totals include zero failed or skipped tests. The generator's two contract cases and the two repeated PostgreSQL selections are already represented in the full-suite counts. The new Vitest assertions initially reproduced the dropped reminder. The browser contract probe reproduced rejected ISO timestamps. Test setup also exposed a reused category name, an incorrect locator, a build occurring while preview served old hashed assets, and an assertion that treated recording and commit as one instant. The corrected run tags catalogue names uniquely, uses the actual precision option, finishes building before starting preview, and compares the two timestamps in chronological order.

Local cold Compose image builds encountered registry resets and incomplete SDK layer downloads. The local integration environment used the clean Release API and production SPA served by Vite preview on the same loopback origin, with PostgreSQL provisioned by the repository Compose service. Both public liveness and API readiness returned healthy. The successful baseline and PR workflows verified the standard Compose build on clean runners, internal readiness and the nginx proxy. [Gate 1 browser and database reports](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47528329152/artifacts/15935919663) · [Backend test reports](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47528329152/artifacts/15935358834)

The full PostgreSQL suite verified the `identity`, `control` and `ims` schemas, seed grants, uniqueness and precision constraints, opening evidence links, append-only history, position invariants and actor/key uniqueness. Populated upgrade tests retained catalogue receipts, opening evidence, ledger history, suppliers and replay. Independent connections exercised same-key conflicts and replays, opposite receipt line orders, overlapping approvals, archive coordination and authorization revocation. Test-only failure injection covered receipt claim, opening evidence, header, movement, position, audit and receipt completion. Rollback left the affected rows intact and permitted the original key to be used deliberately again. Whole-transaction retries were bounded.

### Browser and database reconciliation

The final local `18F001` walkthrough persisted the following values. The same-origin API returned exact decimal strings and reported physical and projection revisions independently.

| Material | PostgreSQL on hand | Reserved | Available | Physical / projection |
| --- | ---: | ---: | ---: | --- |
| Motor | 15 pcs | 0 pcs | 15 pcs | 2 / 2 |
| Slat | 350.750 m | 0 m | 350.750 m | 2 / 2 |
| Paint | 2.500 L | 0 L | 2.500 L | 1 / 2 |
| Guide rail | Pending | 0 m | Null in restricted lookup | 0 / 0 |

Read-only SQL checked the opening batch actors, source and sign-off, two positive opening movements, the paint’s zero establishment without a movement, one receipt header, ordered deltas of `5`, `100.250` and `2.500`, and audit/receipt linkage. Receipt `DN-18F001` had Colombo effective date `2026-12-05`, UTC record time `14:06:13.147301Z` and UTC commit time `14:06:13.201744Z`. Position totals matched the movement sums individually by material. The broader read tests cover pagination and ordering, low-stock equality, null versus zero threshold, archived records and supplier-source redaction.

The receipt browser tests exercise client-side whole-number and supplier exception validation, plus a real server-side precision error on the second line of a multi-line request. The PostgreSQL integration suite exercises zero, negative and fractional input for integer materials, invalid decimal syntax, range and cumulative overflow, missing delivery or exception evidence, archived suppliers or materials, pending or unknown materials and unsupported business dates. Rejections preserve balances, movement history and committed audit and receipt counts. Opening tests exercise duplicate materials, invalid units or quantities, stale revisions, draft ownership and independent rejection.

### Security and usability review

| Finding | Impact and evidence |
| --- | --- |
| Medium inventory integrity, fixed | Switching accounts removed an unresolved reminder and the original actor could lose the operation ID needed for reconciliation. The browser now retains ID, actor and action per actor in tab storage. The exact request body is scoped to the live authenticated session. Tests cover the legacy reminder, sign-out, foreign-actor invisibility, reload, a real 404 and authorized same-key recovery. |
| Medium integration compatibility, fixed | Generated Zod schemas rejected the API's valid `+00:00` timestamps on catalogue and opening reads. The generator now handles RFC 3339 offsets and requires a timezone. Previously stored replies remain compatible. The browser uses the generated schemas on real API responses. |
| Advisory maintenance | NuGet, production npm and Playwright dependency checks reported zero known advisories from the configured sources. The full frontend tooling graph reported one critical and five high advisories in development-only `cross-spawn` and `js-yaml`, plus one low advisory in ESLint's `minimatch`. IMS calls the contract generator with its own OpenAPI JSON and fixed tooling commands. The browser and API do not load those packages at runtime. The tooling findings remain open. [Cross-spawn advisory](https://github.com/advisories/GHSA-ghv9-86vm-4v8m) · [JS-YAML advisory](https://github.com/advisories/GHSA-2883-xcg3-v3hh) · [Minimatch advisory](https://github.com/advisories/GHSA-3924-r96c-gp9w) |
| Low usability | Opening evidence shows the preparer’s UUID. Recorded times are clearly labelled UTC while the design specifies Colombo display. The effective business date and stored UTC instant were verified independently. Staff-facing name and time presentation remain review items. |

Source review covered secure cookie and CSRF handling, first-password restrictions, safe return destinations, authorization on every protected route, account/session revalidation under transaction locks, audit field allowlists, and the actor-scoped status and replay contracts. The authorization tests exercise direct requests with valid authentication and antiforgery. The restricted lookup exposes code, name, unit and available quantity. The runtime role cannot change reserved stock, update or delete ledger history, or read, rewrite or delete audit evidence. Role checks and private internal readiness remain part of the existing same-origin setup.

Fresh screenshot review covered sign-in, the app shell and catalogue, independent opening, the 390 px receipt editor and line-specific rejection, the committed result, movement history, restricted lookup and the unknown-outcome panel. Long labels wrapped inside the line editor. The browser scenarios check Escape focus restoration, visible pending/verified/unknown status, 200% text reflow, protected direct routes and supplier summary visibility. The Vite entry chunk was 613.08 kB minified and 189.22 kB gzip, up from 612.86 kB and 189.20 kB. The existing 500 kB advisory remained. Actual company devices and a full screen-reader evaluation remain pending. [Inventory screenshots](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47528329152/artifacts/15936337570) · [Authentication screenshots](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47528329152/artifacts/15936372427) · [Catalogue screenshots](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47528329152/artifacts/15936875415)

### Gate decision

| Milestone | Status |
| --- | --- |
| Gate 1 implementation | Feature PRs 52–59 merged. IMS-018 verifies the integrated slice and supplies two reviewed-by-test fixes in PR 60. |
| Engineering verification | **Pass with documented limitations.** The local synthetic workflow and clean CI Compose workflow passed. Local image pulls and developer dependency advisories remain documented above. |
| Independent human review | Pending. |
| Company validation | Pending under IMS-001. |
| Production readiness | Pending company acceptance, production operations and remaining hardening. |

## Reproduce the verification build

Use Git, .NET SDK 10.0.404, the manifest's EF tool 10.0.15, Node 24.23.0, pnpm 11.9.0, Playwright 1.65.1 with Chromium, and Docker in Linux container mode. Compose uses PostgreSQL 18.7. Run these commands in a fresh clone at the IMS-018 PR commit. Use a shell without development database or IMS port overrides. The examples use Bash. The [launcher regression](../../scripts/tests/dev-launcher.Tests.ps1) uses PowerShell 7.

```sh
git clone https://github.com/shutter2000-digital/inventory-management-system.git ims-gate-1
cd ims-gate-1
git fetch origin test/ims-018-gate-1-verification
git switch --detach FETCH_HEAD
git rev-parse HEAD
git status --porcelain
dotnet restore backend/Inventory.slnx --locked-mode
dotnet build backend/Inventory.slnx -c Release --no-restore
pnpm --dir frontend install --frozen-lockfile
pnpm --dir tests/e2e install --frozen-lockfile
pnpm --dir tests/e2e exec playwright install --only-shell chromium
node frontend/scripts/generate-api.mjs --check --no-build
```

Start with free loopback ports. The following creates fresh credentials, a unique Compose project and a dedicated API image tag. Keep the same shell open for the subsequent commands.

```sh
umask 077
ims_gate_dir="$(mktemp -d)"
ims_gate_project="ims-gate1-$(openssl rand -hex 4)"
cat > "$ims_gate_dir/gate.env" <<EOF
IMS_POSTGRES_DATABASE=ims_gate1_contract
IMS_POSTGRES_PORT=55439
IMS_WEB_PORT=18089
IMS_POSTGRES_ADMIN_PASSWORD=$(openssl rand -hex 24)
IMS_POSTGRES_MIGRATOR_PASSWORD=$(openssl rand -hex 24)
IMS_POSTGRES_RUNTIME_PASSWORD=$(openssl rand -hex 24)
EOF
cat > "$ims_gate_dir/compose.yaml" <<EOF
services:
  api:
    image: ims-api:$ims_gate_project
  migrate:
    image: ims-api:$ims_gate_project
EOF
ims_compose() {
  docker compose -p "$ims_gate_project" --env-file "$ims_gate_dir/gate.env" \
    -f infra/compose.yaml -f "$ims_gate_dir/compose.yaml" --profile app "$@"
}
ims_compose config --quiet
ims_compose build --no-cache --pull api web
ims_compose up --wait postgres
ims_compose run --rm migrate
ims_compose up --no-build --wait web
export IMS_E2E_BASE_URL=http://127.0.0.1:18089
curl --fail --retry 15 --retry-all-errors "$IMS_E2E_BASE_URL/health/live"
ims_compose exec -T web wget -qO- -T 5 http://api:8080/health/ready
pnpm --dir tests/e2e test
```

The public origin serves `/health/live` and proxies `/api/v1`. Query `/health/ready` on the internal API, as shown above. Migration uses the dedicated migrator service before startup. The API uses a separate runtime role.

Provision the initial synthetic administrator for the generated authentication test. The bootstrap command takes the temporary password through the environment. Keep the password in the shell and out of test output.

```sh
ims_bootstrap() {
  export Identity__Bootstrap__Username=ims-e2e-admin
  export Identity__Bootstrap__DisplayName='Synthetic Gate 1 Administrator'
  Identity__Bootstrap__Password="Synthetic!Temp1$(openssl rand -hex 20)"
  export Identity__Bootstrap__Password
  ims_compose exec -T -e Identity__Bootstrap__Username -e Identity__Bootstrap__DisplayName \
    -e Identity__Bootstrap__Password api dotnet Inventory.Api.dll --bootstrap-admin
  export IMS_E2E_AUTH_USERNAME="$Identity__Bootstrap__Username"
  export IMS_E2E_AUTH_PASSWORD="$Identity__Bootstrap__Password"
}
ims_bootstrap
pnpm --dir tests/e2e test:auth-contract
```

Recreate this project's database for the UI run. The existing staff fixture requires the disposable database name `ims_e2e_ui` and the newly bootstrapped account. It creates the manager, approver, staff viewer, operational viewer, standalone administrator and combined-role accounts. Each account uses the temporary synthetic fixture password for this run. This setup provisions identities. The UI or the authorized API performs all opening and receipt operations.

```sh
ims_compose down --volumes
export IMS_POSTGRES_DATABASE=ims_e2e_ui
ims_compose run --rm migrate
ims_compose up --no-build --wait web
ims_compose exec -T web wget -qO- -T 5 http://api:8080/health/ready
ims_bootstrap
ims_compose exec -T postgres psql -qX -U ims_admin -d ims_e2e_ui < tests/e2e/fixtures/staff-roles.sql
export IMS_E2E_GATE1_TAG="$(openssl rand -hex 3 | tr '[:lower:]' '[:upper:]')"
pnpm --dir tests/e2e test:auth-ui
ims_compose exec -T postgres psql -X -U ims_admin -d ims_e2e_ui -v gate1_tag="$IMS_E2E_GATE1_TAG" \
  < tests/e2e/fixtures/gate-1-evidence.sql
```

The SQL evidence runs in a read-only transaction. It checks that the browser-created materials, ledger, projections, approval, supplier, audit and receipts agree. It reports balances, revisions and timestamps without printing session data, supplier contacts or stored request results. Run it as the disposable database administrator. Negative runtime privilege checks also run under the real `ims_runtime` connection in `PostgreSqlMigrationTests`.

### Walkthrough

Follow this sequence on a fresh UI database or run the inventory Playwright scenarios. The browser suite uses the same values and a six-character suffix for material, category and supplier codes.

| Material | Unit | Precision | Approved opening | Receipt | Expected on hand / reserved / available |
| --- | --- | ---: | ---: | ---: | --- |
| DEMO-MOT, roller shutter motor | pcs | 0 | 10 | 5 | 15 / 0 / 15 |
| DEMO-SLT, aluminium slat | m | 3 | 250.500 | 100.250 | 350.750 / 0 / 350.750 |
| DEMO-PNT, industrial paint | L | 3 | 0.000 | 2.500 | 2.500 / 0 / 2.500 |
| DEMO-RAL, guide rail | m | 3 | Pending | — | Pending, restricted availability null |

1. Sign in as `ims-e2e-manager`. Create a category, select or create piece, metre and litre units, and create the four materials. Set the motor threshold to 10, leave the slat threshold blank and set the paint threshold to 0. Confirm that each material is pending. Create supplier `DEMO-SUP` with a synthetic name and an `example.test` contact, then check its list and detail.
2. In Opening stock, create a draft with the first three lines from the table. Enter observation date `2026-06-10`, source `Synthetic opening sheet <tag>` and optional source row evidence. Save, reopen and submit the draft. The stock positions remain pending before approval.
3. Sign in as `ims-e2e-reviewer` and open the pending batch. Review the source, enter a synthetic decision reason and sign-off `SYN-SIGN-<tag>`, then approve against the current revision. The motor opens at H10, R0, A10 and physical/projection revision 1/1. Paint has verified zero and revision 0/1. Its opening produces establishment evidence without a physical line. For the all-zero and rejection paths, see the second inventory scenario.
4. Return to `ims-e2e-manager`. Receive against the active supplier with reference `DN-<tag>`. Review the three lines in table order and post. Follow the posting link and compare the ordered movements and refreshed balances. The server records a UTC timestamp and derives the effective date in Asia/Colombo.
5. Sign in as `ims-e2e-viewer`. Check stock and movement history and the supplier summary. Then sign in as `ims-e2e-operational` for active-code lookup. Compare an unopened material with an established zero before any receipt to that material. Operational Viewer sees the code, name, unit and available quantity. `ims-e2e-inventory-admin` has account administration scope on its own.
6. Run `pnpm --dir tests/e2e test:auth-ui inventory.spec.ts` on the fresh role fixture. The first scenario uses the same UUID and payload to retrieve the original successful receipt, then checks changed-quantity and changed-action conflicts. The second interrupts an opening approval after commit and retries it with the original request. For the supplier-less receipt, the first interrupted attempt yields a real 404. A deliberate same-key retry commits and loses its response. After navigation, reload and an account switch, the original actor checks status to recover the committed posting. Review current records and coordinate with authorized staff before clearing an unresolved reminder when the payload is unavailable.

The same operation key prevents duplicate transaction effects for the actor. A deliberate new key remains subject to the provisional delivery-reference policy. Supplier-less posting requires a nonblank explanation under the proposed procedure.

### Verification commands and cleanup

```sh
dotnet test backend/tests/Inventory.UnitTests -c Release --no-build
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build \
  --filter 'FullyQualifiedName~PostgreSqlMigrationTests|FullyQualifiedName~OpeningConcurrencyTests|FullyQualifiedName~OpeningIntegrityTests|FullyQualifiedName~StockReceiptConcurrencyTests|FullyQualifiedName~TransactionKernelTests'
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
pwsh -NoProfile -File scripts/tests/dev-launcher.Tests.ps1 -VerifyCompose
actionlint .github/workflows/ci.yaml
git diff --check
```

For a standalone EF model/script check, restore the tool manifest and set `ConnectionStrings__InventoryMigrations` to the project's disposable loopback database using its migrator credential. See the [migration commands](../../backend/README.md#author-migrations). The migration suite applies the idempotent script twice and covers populated upgrades.

Review the test reports and selected screenshots in the PR workflow artifacts. CI keeps the reports, verification SQL output and visual review artifacts for 14 days. Local report copies and representative screenshots are retained under the original checkout's ignored `private/ims-018-evidence/` directory. A fresh browser run writes its screenshots to `tests/e2e/test-results/`.

Use `ims_compose down --volumes` for the disposable project started by this guide. Clear `Identity__Bootstrap__Password`, `IMS_E2E_AUTH_PASSWORD` and the disposable database connection variables from the shell. Delete the generated credential and override files in the temporary directory created for the run.

## Company validation and Gate 2

The [SRS decision register](../requirements/SRS.md#11-outstanding-decisions-and-validation-questions) and [IMS-001](https://github.com/shutter2000-digital/inventory-management-system/issues/1) remain open. The following choices gate irreversible domain or schema decisions.

| Question | Confirmation needed |
| --- | --- |
| Q-01 | Real material codes, categories, units and precision, including slat and paint measurement and any conversions. |
| Q-02 | Single logical stock location and whether finished, damaged or remnant stock needs a distinct identity or location. |
| Q-04 | Job-card reference and uniqueness scope, required fields, activation event and requirements estimation. |
| Q-05 | Reservation authority and priority, partial issues, shortages, cancellation and release behavior. |
| Q-06 | Usable returns, cut remnants, loss dispositions and replacement requirements. |

Q-03 and Q-07 cover named permissions, independent approver availability, observation and sign-off, and approval of new zero baselines. Q-08 covers delivery references, supplier contact scope and supplier-less receipts. Q-09 and Q-10 cover thresholds, viewer disclosure, reports, devices and language. Q-11 covers hosting, operational ownership, retention, backups and recovery. Q-12 covers Colombo current-day posting, backdating and deferred procurement, costing and serial requirements.

[IMS-019](https://github.com/shutter2000-digital/inventory-management-system/issues/19) can use the existing stable material ID, base unit, exact decimal rules and physical transaction executor for synthetic design and tests. Model the proposed Draft/Active lifecycle, a unique external job reference and versioned material requirements. Keep future writes behind the job lock phase, ordered before stock positions, and integrate durable reservation events with release, revision, audit and operation receipts in the same transaction. Requirements cannot fall below existing commitments without a reviewed exception contract. Current fail-closed behavior covers unavailable job locks and runtime reserved-quantity writes. Confirmation of the five questions above is needed before committing production schema or irreversible business rules.
