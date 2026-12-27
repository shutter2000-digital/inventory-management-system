# CI workflows

For local verification use [the PowerShell harness](../../scripts/test-staff-ui.ps1) from the repository root after the [clean setup](../../docs/release/operations.md#repeat-the-demonstration-from-a-clean-checkout). Use one fresh PowerShell 7.3+ process per run.

```powershell
pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Contract
pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Channel chrome
pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Channel msedge
```

The contract run uses Playwright Chromium and the default sign-in limits. The staff run uses a separate database. Only the disposable staff stack in CI and the local harness load [the sign-in limit override](../../infra/compose.browser-tests.yaml) for repeated logins from one address. The normal application and authentication tests retain their own limits. Use `-Grep` for an individual staff scenario. Only full staff runs verify all four tagged SQL datasets.

The foundation workflow verifies pull requests targeting `dev` or `main` and pushes to those branches. The backend job reuses its locked Release build and installs the frozen generator dependencies, then runs `node frontend/scripts/generate-api.mjs --check --no-build`. The check compares the OpenAPI artifact and generated file contents and detects missing and extra files. [Equivalent local commands](../../README.md#checks)

The browser job builds the standard Compose images and runs the signed-out SPA smoke and the generated auth contract tests. It then starts a fresh disposable database for the staff UI, catalogue, inventory and job tests. The inventory scenarios use separate synthetic preparers and approvers to exercise opening, verified receipts, balances, history and recovery after a committed response is lost. The workflow uploads `ims-010-visual-review`, `ims-013-visual-review` and `ims-017-visual-review`. Authentication tracing stays disabled.

The Gate 1 walkthrough uses a synthetic run tag to match browser-created materials, opening evidence and receipt history in PostgreSQL. CI retains the read-only query results and the browser UI report in `ims-018-gate-1-evidence`, and the xUnit reports in `ims-backend-test-reports`. [Gate 1 runbook](../../docs/testing/gate-1.md)

The job spec exercises draft editing, activation, later reservation, release, atomic reallocation, stale review, recovery, and read-only closure history against the real API. CI retains synthetic desktop, tablet and mobile views in `ims-024-visual-review`.

The fulfillment spec exercises mixed-mode issue, reusable return, closure, competing reviews and recovery. The guarded UI database fixture grants synthetic stock-only posting authority to test non-job sources without job visibility. CI uploads `ims-025-visual-review`. Run `pnpm --dir tests/e2e test:auth-ui issue-return-closure.spec.ts` for a focused run.

IMS-026 extends that suite with the tagged two-decimal and verified-zero piece journeys. The read-only Gate 2 query runs in the UI database before teardown. The `ims-026-supported-workflow-evidence` artifact includes its JSON, browser results and the tested synthetic operation keys. The `ims-026-visual-review` artifact includes the additional staff views and recovery. These checks cover the supported workflow. Full gate acceptance also requires the outstanding waste and company decisions. [Gate 2 runbook and traceability](../../docs/testing/gate-2.md)

IMS-031 increment A adds the count and adjustment browser scenarios under the same disposable staff fixture. The separately tagged, read-only PostgreSQL query reconciles the counts, decisions, movement and reservation ledgers, audit and operation recovery. CI retains `ims-031-reconciliation-evidence` and `ims-031-visual-review`. Run `pnpm --dir tests/e2e test:auth-ui reconciliation.spec.ts` for the focused browser suite. [Reconciliation runbook](../../docs/testing/ims-031-reconciliation.md)

IMS-022 uses dedicated synthetic stock-control appointments for the API workflows and checks their existing staff history and readiness screens. CI retains `ims-022-stock-control-evidence` with the browser report, synthetic operation keys and the tagged PostgreSQL reconciliation. Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` for the focused checks. [Stock-control runbook](../../docs/testing/ims-022-waste-writeoff.md)

## Reproduce browser checks locally

```sh
pnpm --dir frontend install --frozen-lockfile
pnpm --dir tests/e2e install --frozen-lockfile
pnpm --dir tests/e2e exec playwright install --only-shell chromium
pnpm --dir tests/e2e test
```

The smoke command can start its own loopback API and Vite. Set `IMS_E2E_BASE_URL` to a synthetic same-origin loopback stack to run against Compose. For each real-auth suite, start a fresh disposable stack, explicitly migrate it, and run the existing bootstrap command using the synthetic username `ims-e2e-admin` and a generated temporary password. Supply that username and password through `IMS_E2E_AUTH_USERNAME` and `IMS_E2E_AUTH_PASSWORD`. [Isolated stack](../../infra/README.md) · [Bootstrap command](../../backend/README.md#provision-the-first-administrator)

- Run `pnpm --dir tests/e2e test:auth-contract` against the first stack.
- For the UI suite, set the fresh disposable database name to `ims_e2e_ui` and bootstrap again. Pipe `tests/e2e/fixtures/staff-roles.sql` into `docker compose … exec -T postgres psql -qX -U ims_admin -d ims_e2e_ui` using that same disposable Compose project. Run `pnpm --dir tests/e2e test:auth-ui`.

For the tagged SQL walkthroughs, define the browser runbook helper with the existing disposable project name and synthetic Compose environment file. Collect each query’s evidence before stopping the stack. [Gate 2 commands](../../docs/testing/gate-2.md#reproduce-and-retain-evidence) · [IMS-031 commands](../../docs/testing/ims-031-reconciliation.md#reproduce-the-focused-evidence)

```sh
ims_compose() {
  docker compose --project-name "$IMS_E2E_PROJECT" --env-file "$IMS_E2E_ENV_FILE" -f infra/compose.yaml --profile app "$@"
}
```

Open the `ims-010-visual`, `ims-013-visual` and `ims-017-visual` folders under `tests/e2e/test-results/` after the UI suite. Inspect desktop, tablet and mobile layouts, including the inventory line editor at 200% text size and keyboard focus on record pickers. Remove the disposable services and their volumes through the same Compose project. [CI provisioning and cleanup commands](ci.yaml)
