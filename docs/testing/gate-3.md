# IMS-038 Gate 3 verification

See the [27 December verification update](verification-update.md) for the later build, test results and outstanding gates. The matrix below describes the original run.

**Outcome: Gate 3 is not met and MVP-ready status is held.** Most mandatory workflows pass at this commit. Several mandatory cases are incomplete, depend on open company decisions, or still need company UAT. They are listed under [What blocks MVP-ready](#what-blocks-mvp-ready). This record does not close issues or approve a release; a human reviewer decides.

The verification is at `dev` commit `5821371` (merge of PR #94, IMS-031 waste replacement UI) on 2026-12-08. All data is synthetic. Work that exists only on unmerged branches is named as such and is **not** counted as passing here.

Traceability: AT-01–09, WF-01–10 (WF-11–14 recorded for information), API-T01–25, UX-T01–23. Dependencies: IMS-026, 031, 033, 035, 037. [Issue #38](https://github.com/shutter2000-digital/inventory-management-system/issues/38) · [Gate 1](gate-1.md) · [Gate 2](gate-2.md)

## Runs at this commit

Commands run on a Windows 11 workstation with .NET 10.0.14, Node with pnpm 11, PostgreSQL 18.7 in Docker 29.7.2 and Playwright 1.65.1 Chromium.

| Check | Command | Result |
| --- | --- | --- |
| Backend build | `dotnet build backend/Inventory.slnx -c Release` | PASS: 0 warnings, 0 errors |
| Backend unit tests | `dotnet test backend/Inventory.slnx -c Release --no-build` | PASS: 132 of 132 |
| Backend integration tests (real PostgreSQL) | same | PASS: 529 of 529 on an otherwise idle machine. A first run while the Docker browser stack was building had 43 timeouts (see below). |
| Frontend lint, typecheck, build | `pnpm run lint`, `typecheck`, `build` in `frontend/` | PASS |
| Frontend tests | `pnpm exec vitest run` | 153–154 of 155 in full parallel runs. 1–3 tests exceed the 5-second default timeout, a different set each run. The affected files pass alone (35 of 35). See below. |
| OpenAPI and generated client match | `node frontend/scripts/generate-api.mjs --check` | PASS: artifacts match |
| Browser suite on a disposable production-build stack | `pnpm --dir tests/e2e test:auth-ui` against `infra/compose.yaml` | 30 of 31 passed. The one failure is the sign-in limit problem below. |

CI on the merged commit is the authoritative run; link it here when reviewing.

## Acceptance tests (AT)

| ID | Requirement | Evidence | Status |
| --- | --- | --- | --- |
| AT-01 | Receive, reserve, issue and return; reconcile H/R/A after every event | Gate 2 walkthroughs in `issue-return-closure.spec.ts` and the `gate-2-evidence.sql` checks; `StockIssueTests`, `StockReturnTests` | PASS |
| AT-02 | Reject negative, zero, excessive and invalid-precision quantities with no ledger change | `StockReceiptTests.InvalidReceiptsRollBackAndLeaveTheirOperationKeysUnresolved`, `TransactionKernelTests`; frontend `quantity.test.ts` | PASS |
| AT-03 | Parallel issues cannot both oversubscribe; duplicates post once | `StockIssueConcurrencyTests.MandatoryTwoConcurrentUnreservedIssuesOfSixFromTenAllowExactlyOne`, `StockReceiptConcurrencyTests` | PASS |
| AT-04 | In-stock write-off only through the approved Director path; post-issue waste bounded without a second deduction | `StockControlTests`; `stock-controls.spec.ts` write-off and source-linked waste scenarios | PASS |
| AT-05 | Count, approve or reject adjustment; stale counts; reservation conflict | `StockReconciliationTests`; `reconciliation.spec.ts` | PASS |
| AT-06 | Role scope, combined grants, revocation, protected recovery, independent approval | `AuthorizationPolicyTests`, `AccountSecurityTests`, `StaffAccountWritesTests`; `auth-ui.spec.ts`, `account-writes.spec.ts` | **PARTIAL**: role editing and password recovery are unavailable at this commit (IMS-032/033 need management approval, D-06) |
| AT-07 | Partial allocation; complete after handover or cancel; release reservations | `JobActivation*`, `JobClosureTests`; `jobs.spec.ts`, `issue-return-closure.spec.ts` | PASS |
| AT-08 | Reconcile all eight operational reports; current versus historical; archived links | `ReportingTests`; `reporting.spec.ts` | **PARTIAL**: seven reports exist. Returns and wastage including post-issue waste is only on the unmerged IMS-034/035 branch. Historical as-of cutoffs wait for Q-12. |
| AT-09 | Category batch with independent Director and signed counts; verified zero once; pending stays distinct | `OpeningWorkflowTests`, `OpeningConcurrencyTests`; `inventory.spec.ts` | **PARTIAL**: system behaviour passes. The signed-count category batch rehearsal on company devices is UAT (IMS-043). No import is offered. |

## Workflows (WF)

| ID | Workflow | Evidence | Status |
| --- | --- | --- | --- |
| WF-01 | Normal job 10/0/10 → 10/3/7 → 7/0/7 → 8/0/8 | Gate 2 piece sequence | PASS |
| WF-02 | Shortage rejected; state unchanged | Gate 2; `JobReservationConcurrencyTests` | PASS |
| WF-03 | Return once; waste does not reduce H; excess return rejected | `StockControlTests.WasteAndReturnsShareOneSourceBudgetWithoutAnotherStockPosting`; `stock-controls.spec.ts` | PASS |
| WF-04 | Count 8 versus 10; distinct approver posts exactly one adjustment | `StockReconciliationTests.CountRequestAndApprovalPreserveEvidenceAndPostExactlyOnce`; `reconciliation.spec.ts` | PASS |
| WF-05 | Stale count after a receipt cannot be approved | `StockReconciliationTests.OffsettingPhysicalMovementsRequireRecountDespiteTheSameOnHand`; `reconciliation.spec.ts` | PASS |
| WF-06 | Cancellation releases reservations, keeps issued stock | `JobClosureTests.CancellationReleasesEveryRemainingReservationAndAdvancesEachProjectionOnce` | PASS |
| WF-07 | Scoped access; revocation hides old results; admin without business grant | `AuthorizationPolicyTests`, `AuthenticationTests`; `auth-ui.spec.ts` | **PARTIAL**: revocation by role change through the UI is unavailable (IMS-032/033). Status revocation passes. |
| WF-08 | Invalid opening posts nothing; approved baseline posts once | `OpeningIntegrityTests`; `inventory.spec.ts` | PASS |
| WF-09 | Two operators issue 6 of 10; at most one succeeds | `StockIssueConcurrencyTests` | PASS |
| WF-10 | Director reviews issue, return/waste, adjustment and correction with audit trail | `AuditReadsTests`; `audit.spec.ts`; `ReceiptCorrectionTests` | **PARTIAL**: corrections exist only for receipt overstatement; the returns/waste report is unmerged |
| WF-11 | Partial activation and stale preview | `jobs.spec.ts` stale plan; `JobActivation*` | PASS (informative) |
| WF-12 | Mobile Director review and shared-device sign-out | — | NOT RUN: company devices (IMS-043) |
| WF-13 | Receipt evidence replay and dates | Replay passes (`TransactionKernelTests`); the date policy waits for Q-12 | PARTIAL (informative) |
| WF-14 | Write-off approval and printed evidence | Approval passes (`stock-controls.spec.ts`); print/export priority waits for Q-09c | PARTIAL (informative) |

## API tests (API-T)

Covered means an automated test exercises the case at this commit.

| ID | Case | Main evidence | Status |
| --- | --- | --- | --- |
| API-T01 | Anonymous or disabled gets JSON 401 | `AuthenticationTests.ProductionUsesSecureHostOnlyCookiesAndJsonChallenges` | PASS |
| API-T02 | CSRF required for writes | `AuthorizationPolicyTests.ExplicitPoliciesAndAntiforgeryDenyUnauthorizedOperationsBeforeTheirHandler` | PASS |
| API-T03 | Operational Viewer limited fields; job/history/report/export denied | `AuthorizationPolicyTests.RbacT09T10_LookupUsesScopedDtoAndRestrictedRecordsAreUndisclosed` | PASS (export checked at permission level; no export route at this commit) |
| API-T04 | Admin has no business access; no self-grant | `AuthorizationPolicyTests`, `StaffAccountWritesTests` | PARTIAL: role editing not implemented |
| API-T05 | Receipt replay returns the exact result | `StockReceiptTests.PostsExactQuantitiesAndKeepsOrderedHistoryAndOriginalReplay` | PASS |
| API-T06 | Changed payload on same key returns 409 | `TransactionKernelTests.SameActorConcurrentConflictingRequestCommitsExactlyOnePayload` | PASS |
| API-T07 | Lost-response recovery; no cross-actor lookup | `TransactionKernelTests.RecoversDurableOutcomeAfterAResponseIsLostAndTheColomboDateRollsOver` | PASS |
| API-T08 | One invalid line rolls back the whole receipt | `StockReceiptTests.InvalidReceiptsRollBackAndLeaveTheirOperationKeysUnresolved` | PASS |
| API-T09 | No oversubscription under concurrency | `StockIssueConcurrencyTests`, `JobReservationConcurrencyTests` | PASS |
| API-T10 | Reserve then issue gives correct H/R/A and links | `StockIssueTests.ScenarioA_ReservedIssuesSupportSingleSplitAndSameReservationAcrossLines` | PASS |
| API-T11 | Return and waste capacity under concurrency | `StockReturnConcurrencyTests`, `StockControlTests.WasteSharesJobAndSourceGatesWithCompetingCommands` | PASS |
| API-T12 | Wrong-job or unauthorized issue denied | `StockIssueTests.HistoryFilterRedactionAuthReplayAcrossMidnightAndRevocationWorkSafely` | PASS |
| API-T13 | Count does not move stock; offsetting changes invalidate approval | `StockReconciliationTests.OffsettingPhysicalMovementsRequireRecountDespiteTheSameOnHand` | PASS |
| API-T14 | Self-approval denied; independent approval posts once | `StockReconciliationTests.ConcurrentDistinctDecisionsCommitOnePosting`, `OpeningWorkflowTests` | PASS |
| API-T15 | Adjustment below reserved needs reconciliation | `StockReconciliationTests.ReservationOnlyChangesRequireLiveCapacityCheckAndAllowRetryAfterRelease` | PASS |
| API-T16 | Close/cancel releases reservations, blocks issues, allows historical return | `JobClosureTests`, `JobClosureAuthorizationTests`, `StockReturnTests` | PASS |
| API-T17 | Unsafe correction rejected; original kept | `ReceiptCorrectionTests` | PARTIAL: receipt overstatement only |
| API-T18 | Zero opening; duplicate and invalid batches rejected atomically | `OpeningWorkflowTests`, `OpeningConcurrencyTests`, `OpeningIntegrityTests` | PASS |
| API-T19 | Unit history and archive rules | `CatalogueTests`, `TransactionKernelTests.MovementHistoryKeepsArchivedMaterialAndTheHistoricalUnit` | PASS |
| API-T20 | Stale updates return 409; revocation applies next request | `SupplierIntegrityTests`, `AccountSecurityTests.RbacT19_AdmittedMutationRechecksPermissionUnderTheAccountLock` | PASS |
| API-T21 | Historical reports; exports match scoped filters | — | NOT COVERED: historical cutoffs wait for Q-12; CSV export is only on the unmerged IMS-040 branch |
| API-T22 | Separate audit scopes; no secrets in errors or logs | `AuditReadsTests`, `TransportContractTests.UnexpectedAndBusinessErrorsUseSafeProblemDetails` | PARTIAL: no test inspects log output for secrets |
| API-T23 | DTOs match the generated client | `OpenApiContractTests`; `generate-api --check` | PASS |
| API-T24 | p95 ≤ 2 s at the declared volume | Only on the unmerged IMS-041 branch ([evidence](ims-041-evidence.md) when merged) | NOT COVERED at this commit |
| API-T25 | Job exception approval executes only the bound proposal | `JobRequirementReductionTests`, `StockControlTests.ApprovedWasteReplacementPostsOneBoundIssueAndKeepsItsSourceBudgetAfterReturn` | PARTIAL: exceptional settlement, overrun and closure are not implemented (IMS-030 follow-on) |

## UI tests (UX-T)

| ID | Case | Main evidence | Status |
| --- | --- | --- | --- |
| UX-T01 | Login failure, forced password change, sign-out clears data | `auth-ui.spec.ts`; `app.test.tsx`, `session.test.ts` | PASS |
| UX-T02 | Role navigation; direct URLs denied | `permissions.test.ts`, `app.test.tsx`; `auth-ui.spec.ts` | PASS |
| UX-T03 | Operational Viewer limited | `auth-ui.spec.ts`, `catalogue.test.tsx` | PASS |
| UX-T04 | Exact quantity input | `quantity.test.ts`, `catalogue.test.tsx` | PASS |
| UX-T05 | Pending opening distinct from zero | `inventory.test.tsx`, `jobs.test.tsx` | PASS |
| UX-T06 | Receipt errors mapped to lines | `inventory.test.tsx` | PASS |
| UX-T07 | Reserved issue shows committed H/R/A | `issue-return-closure.spec.ts` | PASS |
| UX-T08 | Return and waste without a double deduction | `stock-controls.spec.ts`, `fulfillment.test.tsx` | PASS |
| UX-T09 | Conflicts offer refresh; never clamp | `issue-return-closure.spec.ts`, `jobs.spec.ts` | PASS |
| UX-T10 | Job actions match state | `jobs.spec.ts`, `fulfillment.test.tsx` | PASS |
| UX-T11 | Stale count needs recount | `reconciliation.test.tsx`, `reconciliation.spec.ts` | PASS |
| UX-T12 | Self-approval unavailable | `inventory.test.tsx`, `reconciliation.test.tsx` | PASS |
| UX-T13 | Below-reserved adjustment conflict | `reconciliation.spec.ts` | PASS |
| UX-T14 | Correction keeps history; unsupported reversal not offered | `stock-controls.spec.ts` | PARTIAL: receipts only |
| UX-T15 | Zero opening, sign-off, duplicate error | `inventory.test.tsx`, `inventory.spec.ts` | PARTIAL: no UI test for an already-established material |
| UX-T16 | Lost response and same-key retry | `business-operations.test.ts`, `inventory.test.tsx`, `reconciliation.spec.ts` | PASS |
| UX-T17 | Revocation clears data | `session.test.ts`, `fulfillment.test.tsx`, `users.test.tsx` | PASS |
| UX-T18 | Reports: current versus as-of; unit totals; scoped CSV | `reporting.test.tsx`, `reporting.spec.ts` | PARTIAL: no as-of history (Q-12); CSV and print only on unmerged branches |
| UX-T19 | Account admin authorization; no self-grant UI | `users.test.tsx`, `account-writes.spec.ts` | PARTIAL: grant and recovery screens not implemented |
| UX-T20 | Keyboard-only routine flows | `app.test.tsx` focus restore | PARTIAL: keyboard browser test is on the unmerged IMS-041 branch; receipt, issue and review are not keyboard-driven in tests |
| UX-T21 | Chrome/Edge, narrow viewport, zoom | `auth-ui.spec.ts`, `inventory.spec.ts` reflow | PARTIAL: Chromium only at this commit; real devices need UAT |
| UX-T22 | Colombo time, loading/empty/error/refresh states | `inventory.test.tsx`, `reporting.test.tsx` | PARTIAL: stale indicators not asserted |
| UX-T23 | Unsupported job exceptions blocked; bound proposal | `stock-controls.spec.ts`, `permissions.test.ts` | PARTIAL: no test that unsupported exception paths are blocked in the UI |

## What blocks MVP-ready

1. **Waiting for management approval:** account role editing and password recovery, IMS-032/033 (D-06). Affects AT-06, WF-07, API-T04, UX-T19.
2. **Waiting for company decisions:**
   - historical as-of reports and the date policy (Q-12);
   - output formats and priorities (Q-09c).
   Affects AT-08, API-T21, UX-T18, WF-13/14.
3. **Built but not merged:**
   - returns and wastage report, print and CSV export (IMS-034/035/040);
   - performance and keyboard evidence (IMS-041).
   Each needs review and merge, then a re-run of this record.
4. **Not implemented:**
   - corrections other than receipt overstatement;
   - exceptional job settlement, overrun and closure (IMS-029/030 follow-ons).
   Affects WF-10, API-T17/25, UX-T14/23.
5. **Needs company UAT:** mobile Director approval, shared-device switching, signed-count category batch rehearsal (IMS-043). Affects AT-09, WF-12.
6. **Test gaps to close:** a log-secret check (API-T22) and UI checks for duplicate establishment, stale indicators and blocked exception paths (UX-T15/22/23).

## Known test-environment problems

**Load-sensitive timeouts.** These suites are sensitive to machine load:

- The first backend run overlapped the Docker build of the browser stack, and 43 integration tests failed on timeouts. A rerun on the same commit with nothing else running passed 529 of 529.
- Repeated full frontend runs fail 1–3 tests at the 5-second Vitest default, in `catalogue`, `fulfillment` and `reconciliation` tests. The same files pass when run alone.

Neither is a product defect, but both make local evidence noisy. A dedicated follow-up should raise the timeouts of the slow component tests or reduce parallelism.

**Sign-in limit in the browser suite.**

`stock-controls.spec.ts` › "requests a waste replacement and posts only the independently approved quantity" can fail locally with "Too many attempts. Try again in 60 seconds." at sign-in. The suite signs in many times within a minute from one address, against default limits of 60 per address and 15 per account per minute. This is a test-stack configuration problem, not a product defect; it should be fixed separately.
