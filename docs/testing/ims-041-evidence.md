# IMS-041 security, accessibility and performance evidence

See the [27 December verification update](verification-update.md) for the repeat load test, Chrome and Edge staff workflows, keyboard coverage and recovery evidence.

This record covers the engineering evidence that can be produced without company devices or a production environment. It starts from `dev` at `5821371` (merge of PR #94). All data is synthetic. Results are as measured on 2026-12-08; nothing here is a production or UAT result.

Traceability: NFR-01–04/06/08–11, API-T24, UX-T20/21. [Issue #41](https://github.com/shutter2000-digital/inventory-management-system/issues/41)

## Summary

| Area | Evidence | Result |
| --- | --- | --- |
| NFR-03 / API-T24 performance | New opt-in load test at the declared volume | **Engineering target met** on a developer workstation. Not a production measurement. |
| NFR-02 concurrency and integrity | Existing PostgreSQL integration suites | PASS (see below) |
| NFR-01 least privilege and scoped recovery | Existing authorization, runtime-role and recovery suites | PASS (see below) |
| Migration | Every integration run migrates an empty database with separate migrator and runtime roles | PASS |
| UX-T20 keyboard | New keyboard-only browser test | PASS in Chromium and Edge for sign-in, skip link, navigation to reports and a filter change. Other routine flows are not keyboard-driven yet. |
| UX-T21 zoom, reflow and browsers | New and existing browser tests | PASS at 200% text and 320 CSS px; full suite run in Chromium and Microsoft Edge. |
| NFR-04 real devices, mobile Director approval, shared-device switching | Company UAT | **NOT RUN** — needs authorized company devices (IMS-043). |
| Screen-reader walkthrough | Manual | **NOT RUN** |

## Performance (NFR-03, API-T24)

**Target.** 2 seconds p95 for routine reads and posts with 10 concurrent synthetic users, 1,000 materials and 50,000 movements (SRS NFR-03). The company expects roughly 2–4 concurrent users and 15–30 transactions a day.

**Harness.** [`PerformanceEvidenceTests`](../../backend/tests/Inventory.IntegrationTests/PerformanceEvidenceTests.cs) is skipped unless `IMS_PERF=1`. It seeds through the real API, so every database rule applies:

- 1,000 materials and 10 independently approved opening batches of 100 lines (1,000 opening movements);
- 490 receipts of 100 lines, bringing the ledger to 50,000 movements (checked by SQL before measuring);
- 10 named accounts signed in at once: six Factory Managers, two Management Approvers and two Staff Viewers;
- each user runs one unmeasured warm-up round and then 20 measured rounds of: stock balance page, one material's balance, movements filtered by material, latest movements page, the balance report with unit totals and the dashboard (reporting roles), and a one-line receipt (managers).

The test fails if any operation's p95 exceeds 2 seconds and writes the table below.

```bash
cd backend
dotnet build Inventory.slnx -c Release
IMS_PERF=1 IMS_PERF_OUTPUT=perf-result.md dotnet test tests/Inventory.IntegrationTests -c Release --no-build \
  --filter "FullyQualifiedName~PerformanceEvidence"
```

**Environment.** Windows 11 Pro 10.0.26200, 16 logical CPUs, .NET 10.0.14, in-process ASP.NET Core test server, PostgreSQL 18.7 in Docker 29.7.2 through Testcontainers on the same machine. Seeding took 77 s; the measured run took 17.7 s for 1,240 requests.

| Operation | Requests | p50 ms | p95 ms | Max ms | Target p95 ms | Result |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| GET balance report with unit totals | 160 | 58 | 71 | 82 | 2000 | Met |
| GET dashboard | 160 | 319 | 362 | 383 | 2000 | Met |
| GET movements (latest page) | 200 | 273 | 312 | 352 | 2000 | Met |
| GET movements (material filter) | 200 | 64 | 75 | 79 | 2000 | Met |
| GET stock balance (one material) | 200 | 42 | 49 | 68 | 2000 | Met |
| GET stock balances (page) | 200 | 48 | 59 | 78 | 2000 | Met |
| POST receipt (one line) | 120 | 94 | 130 | 215 | 2000 | Met |
| All routine requests | 1240 | 64 | 332 | 383 | 2000 | Met |

**Limitations.**

- The API runs in-process: there is no Nginx proxy, TLS or real network. Browser rendering time is not included.
- The database shares the workstation and has no production tuning, backups or competing workloads.
- The unfiltered latest-movements page and the dashboard are the slowest reads. They are the first to watch as history grows.
- The result must be repeated in the company-owned target environment once IMS-042 selects it.

## Integrity, least privilege, recovery and migration (NFR-01/02)

These are existing suites. They ran in full on 2026-12-08 against a real PostgreSQL 18.7 container: 132 unit and 533 integration tests passed on the reporting branch built from this commit.

| Concern | Representative tests |
| --- | --- |
| Concurrent issues cannot oversubscribe stock (AT-03, WF-09) | `StockIssueConcurrencyTests.MandatoryTwoConcurrentUnreservedIssuesOfSixFromTenAllowExactlyOne`, `JobReservationConcurrencyTests.TwoJobsCompetingForTenUnitsCannotReserveThirteen` |
| Returns and waste share one source budget under contention | `StockReturnConcurrencyTests.ConcurrentReturnsOfSixAgainstTenRestoreStockOnlyOnce`, `StockControlTests.WasteSharesJobAndSourceGatesWithCompetingCommands` |
| Idempotent replay and lost-response recovery | `StockReceiptConcurrencyTests.ConcurrentSameActorClaimsReplayTheSameReceiptOrRejectChangedPayload`, `TransactionKernelTests.RecoversDurableOutcomeAfterAResponseIsLostAndTheColomboDateRollsOver` |
| Runtime role cannot bypass ledger rules | `OpeningIntegrityTests.RuntimeCannotInitializeAPositionDirectlyOrChangePostedOpeningHistory`, `JobActivationRuntimeTests.DatabaseTriggersBlockRuntimeLifecycleBypassUnderAllocationAndPopulatedDowngrade` |
| Least privilege and scoped records | `AuthorizationPolicyTests.RbacT09T10_LookupUsesScopedDtoAndRestrictedRecordsAreUndisclosed`, `AccountSecurityTests.RbacT19_AdmittedMutationRechecksPermissionUnderTheAccountLock` |
| Scoped recovery and revocation | `StockReceiptTests.ChecksCsrfCurrentPermissionsAndScopeForWritesReplayRecoveryAndHistory`, `AuthenticationTests.NextRequestRejectsDeactivatedAccountsAndStaleAuthorizationVersions` |
| Migration with separate credentials | `PostgreSqlTestDatabase` creates distinct `ims_migrator` and `ims_runtime` roles; every integration class migrates an empty database before use |

Backup, restore and production credentials belong to IMS-042 and are not covered here.

## Keyboard, zoom and browsers (UX-T20/21)

**Keyboard.** [`keyboard.spec.ts`](../../tests/e2e/keyboard.spec.ts) uses only the keyboard to:

- sign in;
- reach **Skip to content** and move focus to the main region;
- reach **Reports** in the primary navigation, with a visible focus indicator;
- open the **Stock level** filter, choose **Low stock** with the arrow keys and confirm that the URL and focus are kept.

The app moves focus into the page content after navigation, so earlier controls are reached with Shift+Tab. Lookup, receipt, issue and independent review are not yet driven by keyboard in a browser test.

**Zoom and reflow.** The same test checks 200% root text size at 1280 px and a 320 CSS px viewport (equivalent to 400% zoom) without horizontal scrolling. Existing specs already check sign-in reflow at 320–1280 px with 200% text, and the Gate 1 inventory screens at mobile, tablet and desktop widths.

**Browsers.** `tests/e2e/auth-ui.config.ts` now accepts `IMS_E2E_CHANNEL=msedge` or `chrome` to run the whole suite in an installed branded browser. Run on a disposable Docker stack (`infra/compose.yaml`, production build behind the same-origin proxy):

| Browser | Keyboard test alone | Full `test:auth-ui` suite (32 tests) |
| --- | --- | --- |
| Playwright Chromium 1.65.1 | PASS | 31 passed, 1 failed (the existing sign-in limit problem below) |
| Microsoft Edge 158.0.4370.61 | PASS | 31 passed, 1 failed (the same existing problem) |

**Existing problem found.** `stock-controls.spec.ts` › "requests a waste replacement and posts only the independently approved quantity" fails locally with "Too many attempts. Try again in 60 seconds." at sign-in. It fails in the same way with the new keyboard test excluded, so it was present at `5821371`. The suite signs in many times within a minute from one address, and the default sign-in limits are 60 per address and 15 per account per minute. CI is slower and may stay under them. This should be fixed separately, for example by giving the e2e stack higher limits; it is not a product defect.

## Not done and needing company action

- Mobile Director approval and shared-device account switching on actual company devices (NFR-04, WF-12) — IMS-043 UAT.
- Performance in the selected production topology — after IMS-042.
- Screen-reader walkthrough and keyboard coverage of receipt, issue and review screens.
- Human review of this record.
