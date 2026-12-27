# IMS verification update, 27 December 2026

**Engineering demonstration only.** This updates the [Gate 2 run](gate-2.md), [Gate 3 matrix](gate-3.md) and [quality measurements](ims-041-evidence.md). It preserves their original results. Company UAT, signed opening, release authorization, human review and CI on this branch are outstanding. No issue closure or production readiness is asserted.

Source revision `fcfb588193b6d0d635fa72f1304a141a9875662b` on `feat/ims-038-045-verification-and-handover` builds on `dev` at `3694dc61a5ba2c4fe718bf513b63f73c3057a8b0`. The documentation follows the tested source. No schema migration was added.

For a clean repeat, `git archive` exported that revision into an empty directory. An offline install lacked a Playwright package. Both frozen pnpm installs succeeded using the normal package store. The browser harness built the two container images from tracked files and applied all 26 migrations with temporary credentials. This exercised a clean source tree on the same workstation with cached Docker layers.

## Local checks

Host Windows 10.0.26300, 16 logical CPUs, .NET SDK 10.0.404 and runtime 10.0.15, Node 26.12.1, pnpm 11.9.0, Playwright 1.65.1, Docker Desktop with engine 29.5.2 and Linux containers. Node printed an engine warning on the host. The production builds use the pinned [image versions](../release/handover.md#software-and-data-boundary), including Node 24.23.0. PostgreSQL 18.7 was used for integration, browser, load and restore checks.

| Commands from repository root | Observed result |
| --- | --- |
| `dotnet restore backend/Inventory.slnx --locked-mode` then `dotnet build backend/Inventory.slnx -c Release --no-restore` | Passed, 0 build warnings and 0 errors. |
| `dotnet test backend/tests/Inventory.UnitTests -c Release --no-build` | 132 passed. |
| `dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build` | 542 passed both before and after the paging change. The final suite took 6 min 50 s. The one opt-in load test was skipped here and passed separately. |
| `node frontend/scripts/generate-api.mjs --check --no-build` | OpenAPI and generated client matched after regeneration. |
| `pnpm --dir frontend lint`, `typecheck`, `test`, `build` | All passed. 164 tests across 15 files. Three Vitest workers limit contention without changing timeouts. Vite warned about a main chunk above 500 kB. |
| `pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Contract` | Chromium signed-out smoke and generated authentication client each passed on a fresh database with normal sign-in limits. |
| `pwsh -NoProfile -File scripts/test-staff-ui.ps1 -Channel chrome` then `-Channel msedge` | Both browsers passed 34/34 scenarios and all four SQL checks before and after the paging change. Clean archive runs took 4.8 min in Chrome 159.0.8154.113 and 3.1 min in Edge 159.0.4402.78, both headless. |
| `pwsh -NoProfile -File scripts/test-demo-identity.ps1` with `IMS_E2E_CHANNEL=chrome` | One synthetic enrollment, role change and recovery scenario passed. PostgreSQL verified two independently authorized role changes against audit and receipts. [Boundaries](ims-032-demo-identity.md) |

Use the [setup instructions](../release/operations.md#repeat-the-demonstration-from-a-clean-checkout) for dependencies, clean migration and browser runs. The disposable staff suite alone raises per-minute sign-in limits to 180 per address and 60 per account. The test stack returned a transient readiness 503 during startup under load. The harness and workflow now retry readiness up to ten times. An early Chrome run passed 33/34 when the new keyboard case pressed Enter before focus moved. Waiting for the option to receive focus fixed the targeted and full runs. Container startup also reported a missing `libgssapi_krb5.so.2`. Password-based PostgreSQL connections succeeded. Integrated authentication was not exercised.

## Expected and observed workflow results

The [original traceability matrix](gate-3.md) identifies individual tests. The table below records the exercised behavior and remaining limits for the open work.

| Scope | Expected check and observed outcome |
| --- | --- |
| IMS-021–026, AT-01–04/07, WF-01–03/06/09 | Verified zero, receipt, reservation, reserved issue and reusable return reconciled on hand / reserved / available as 10/0/10 → 10/3/7 → 7/0/7 → 8/0/8. Mixed and two-decimal issues, release, reallocation, changed previews, completion, cancellation and same-key recovery passed. Two unreserved issues of six against ten produced one success. Separate approved waste after issue left 8/0/8. Approved store damage left 7/2/5. |
| IMS-027–031, AT-05, WF-04/05/10, API-T13–17/25, UX-T11–14/23 | Observation and request did not move stock. Independent approval posted the exact difference once. Self-approval, stale physical versions, excess dispositions and deductions below reserved were blocked. Verified receipt overstatement compensation preserved the original and rejected unsafe dependencies. Requirement reduction, replacement, overrun and settlement were bound to specific proposals. The closed job offered no new override actions. |
| IMS-032–033, AT-06, WF-07, API-T04, UX-T19 | Named inactive creation, guarded status changes, access denial and revocation passed. One-use credentials and signed role changes were exercised **only** with synthetic users on loopback. [D-01–06](../requirements/ims-032-account-administration.md) still gate company use. |
| IMS-034–035/040, AT-08, API-T21, UX-T18/27 | Verified current stock and low availability, receipts and issues by date, usage, shortages, returns and wastage, count discrepancies and adjustments. Pending opening stayed distinct from zero. Ordinary issues, replacements, overruns and their returns reconciled separately. Per-material and unit grouping, restricted filters, CSV escaping, audit, 10,000-row ceiling and sign-out during download were checked. Print tests captured authorized content and its removal after printing. A physical printer was not tested. |
| IMS-036–038, API-T22/23, UX-T15/16/22 | Separate business and security audit reads and denials passed. Captured authentication logs did not contain the tested rejected or valid password, session cookie or antiforgery values. Duplicate establishment error, stale refresh warning, access loss, lost response recovery and generated contract checks passed. |
| IMS-038/041, AT-09, WF-08/11/12, UX-T20/21 | Verified independent opening, all-zero establishment, partial allocation, keyboard sign-in, skip link, reporting filter, lookup, receipt and internal issue. Report layout fit at 200% root text size and at 320 CSS pixels. Phone viewports were simulated. Actual devices, browser zoom controls, assistive technology, signed category counts and shared-device UAT remain unobserved. |

The [Gate 1](../../tests/e2e/fixtures/gate-1-evidence.sql), [fulfillment](../../tests/e2e/fixtures/gate-2-evidence.sql), [reconciliation](../../tests/e2e/fixtures/reconciliation-evidence.sql) and [control](../../tests/e2e/fixtures/stock-controls-evidence.sql) queries run on the browser database before teardown. They compare committed records independently of the displayed pages. The final Chrome run matched 60 fulfillment audit entries, 53 reconciliation checks and 13 damage and waste assertions. Synthetic results and operation keys remain in ignored local evidence folders.

## Ten-user measurement

Run this separately from the ordinary suite, with Docker available.

```powershell
$env:IMS_PERF = '1'
dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build --filter FullyQualifiedName~PerformanceEvidence
```

The [load test](../../backend/tests/Inventory.IntegrationTests/PerformanceEvidenceTests.cs) verifies 1,000 materials and 50,000 movements before the run. Six managers, two directors and two viewers use an in-process ASP.NET Core test server and Docker PostgreSQL. Each performs one warm-up and 20 measured iterations. The target is p95 ≤ 2,000 ms **for each operation**.

The initial baseline measured 383 ms overall and 395 ms for the latest movements page. A repeat before query tuning failed at **3,502 ms** for that page even though the overall p95 was 379 ms. Both measurements are retained because timing varied. The updated query selects ordered movement IDs before joining display details. Count, key selection and details use one repeatable-read transaction. Regression checks cover filters, page order, lines within a posting and pages past the end.

The repeat at 10:01 UTC used 71 seconds of setup and 14.8 seconds of measured work. Every operation met the engineering target in this run.

| Operation | Requests | Median ms | p95 ms | Maximum ms |
| --- | ---: | ---: | ---: | ---: |
| Balance report with unit totals | 160 | 70 | 109 | 173 |
| Dashboard | 160 | 255 | 367 | 464 |
| Latest movements | 200 | 101 | 139 | 208 |
| Movements for one material | 200 | 67 | 98 | 146 |
| One material balance | 200 | 50 | 76 | 92 |
| Stock balances page | 200 | 57 | 89 | 101 |
| One-line receipt | 120 | 109 | 199 | 267 |
| All requests | 1,240 | 75 | 265 | 464 |

## Backup and recovery

The [isolated restore test](../../backend/tests/Inventory.IntegrationTests/BackupRestoreTests.cs) used a 505,581-byte custom-format archive and verified its checksum on an empty second container. Times below are UTC on 27 December 2026.

| Event | Time |
| --- | --- |
| Backup started | 09:37:27.6866551 |
| Archive and checksum copied | 09:37:28.0677736 |
| Simulated incident after another receipt | 09:37:28.1964958 |
| Restored API ready | 09:37:31.9693478 |
| Integrity checks completed | 09:37:32.2591259 |

Backup age at incident was **0.510 s** and measured recovery through verification was **4.062 s**. A receipt of ten, reservation of three and issue of two restored to 8/1/7. The later receipt of five was absent as expected. Fresh sign-in, runtime grants, actor isolation, ledger sums, reservation events, audit, same-key replay and readiness passed. The final integration suite repeated the drill successfully. Separate shell checks rejected absent database settings, a relative destination and a missing directory.

These local observations fell inside the provisional 24-hour and four-hour limits. They exclude off-site retrieval, production volume, key escrow, operator response and network cutover. The proposed [backup schedule](../release/operations.md#backup-schedule-for-operator-review) has not been enabled.

## Outstanding decisions

- Team review of [IMS-028](ims-028-acceptance-design.md) and appointed authorities are still required. The implemented correction is [one eligible receipt overstatement](../adr/031-receipt-overstatement-correction.md). Other compensation variants and automatic reservation restoration remain unavailable.
- The [company register](../requirements/company-validation.md) covers restricted staff roles, audit scope, device checks, repeated delivery references and authorized deployment. Same-key retry does not detect a second request for the same delivery.
- Historical balances and late posting need Q-12. Q-09c leaves dedicated PDF, month-end views and trends for prioritization. New stock entries use the current Colombo day. The [CSV and print scope](../adr/032-returns-waste-report-and-csv-export.md) covers the first proposed increment.
- Q-07d defers optional IMS-039 until mandatory verification and prioritization. There is no bulk upload or commit path. Use signed manual opening with separate approval. The [UAT plan](../release/uat.md) and [handover](../release/handover.md) describe what remains before adoption.
