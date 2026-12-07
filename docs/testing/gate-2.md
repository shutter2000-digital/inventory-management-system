# IMS-026 Gate 2 verification

The verification starts from `dev` at `b5d50ba9a0fad27d1f469a4674041529130e8450`. IMS-025 merged in PR #71 at `1be2768994ae996b619473a9f0f320ce0799e8b2`. Its merge and the subsequent PR #69 merge have identical trees and both post-merge workflows passed. IMS-018 is closed and IMS-025 is open for its acceptance review. [Post-merge IMS-025 CI](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47690097799) · [Refreshed dev CI](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47692266373)

Issue #26 traces to **WF-01–03/06/09 and AT-01–04/07**. The [IMS-025 evidence](ims-025.md) covers the original two-decimal walkthrough, mixed-batch validation, competing returns, stock-only permissions, operation recovery and stale closure. The integrated verification extends that walkthrough and uses a separate piece-count material for the original issue #26 sequence.

## Acceptance traceability

| Requirement | Verification | Expected | Observed | Status |
| --- | --- | --- | --- | --- |
| WF-01, AT-01 | Staff browser scenarios and SQL checkpoints | Verified zero, receive 10, reserve 3, issue reserved 3 and return 1 with matching balances and linked evidence. | The separate piece scenario reached `8/0/8`, with source capacity 2 and live net issued 2. The length scenario matched every checkpoint below. | PASS |
| WF-02, AT-02 | Allocation and mixed-issue UI, real rejected server request, PostgreSQL constraints | Show shortage, reject excess and invalid-precision quantities, and preserve prior state. | The partial preview showed 4 available for demand 10. The valid reserved line and excessive unreserved line were rejected together with `stock.insufficientAvailable`. The position, reservations and history were preserved and no durable success receipt existed. | PASS |
| WF-06, AT-07 | Browser job workflows and SQL revisions, readiness and closures | Full, partial and zero allocation. Enforce ordinary closure blockers and release unused reservations on cancellation. | Full 3 of 3, partial 4 of 10 and zero of 3. Completed A preserved reviewed net issued 10 after the live value fell to 9. B released its remaining reservation. The piece job remained Active at net 2 of 3. | PASS |
| WF-09, AT-03 | PostgreSQL contention and rollback suites. Browser recovery and SQL receipts. | No duplicate or partial write, negative availability or competing over-allocation. | One committed return survived a lost response. An identical retry replayed the original result, a changed payload was rejected, and SQL found no success receipt for the rejected issue, return or closure. See the contention coverage below. | PASS |
| WF-03, AT-04 | Q-06 and IMS-028 review and inspection of staff actions | Record post-issue waste separately and verify controlled in-stock write-off and capacity limits. | Reusable return capacity and traceability passed. Waste and write-off commands await reviewed policy and implementation. | **BLOCKED** |
| Issue #26 negative paths and permissions | Same-origin tests, fulfillment components and PostgreSQL authorization tests | Current grants bound direct routes, history, recovery and job closure. | Stock-only staff issued and returned non-job stock. Job links and source dispositions were concealed. Read-only staff could inspect eligible dispositions and were denied mutations and another actor’s operation. | PASS |
| Issue #26 evidence | Pinned toolchain, browser and SQL artifacts | Reproduce from a fresh disposable stack and retain inspectable evidence. | The verification used the production build, API, same-origin proxy and PostgreSQL. The PR links the exact CI run and evidence. | PASS |
| Issue #26 peer review | Human review of evidence and scope | Review the verification and outstanding decisions. | Review is pending. | NOT RUN |

The principal scenarios are in [the staff fulfillment spec](../../tests/e2e/issue-return-closure.spec.ts). The independent read-only oracle is [gate-2-evidence.sql](../../tests/e2e/fixtures/gate-2-evidence.sql). The staff spec remains enrolled in `test:auth-ui` alongside the existing Gate 1, IMS-024 and IMS-025 coverage.

## Integrated two-decimal walkthrough

Use `ims-e2e-manager` for catalogue, receipts, jobs and issues, `ims-e2e-reviewer` for independent opening approval and `ims-e2e-non-job` for the internal issue and return. Each role is synthetic. The harness creates `JM-<tag>-0` with a two-decimal base unit and jobs `FUL-A-<tag>` and `FUL-B-<tag>`. H is on hand, R is reserved and A is available. Q is approved demand, G is gross issued, T is reusable returned, I is net issued, S is the job’s outstanding reservation, U is unallocated demand and D is remaining issue demand.

| Operator step | Expected H/R/A | Observed H/R/A |
| --- | --- | --- |
| Independently approve opening 2.00, then receive 2.00 | 4/0/4 | 4/0/4 |
| Create A with 9.00, revise the draft to 10.00 and inspect its first revision. Activate, allocating 4.00 | 4/4/0 | 4/4/0 |
| Activate B at demand 3.00 with zero allocation | 4/4/0 | 4/4/0 |
| Receive another 8.00 | 12/4/8 | 12/4/8 |
| Explicitly reserve 2.00 for B | 12/6/6 | 12/6/6 |
| Reallocate 1.00 from B to A under a single receipt | 12/6/6 | 12/6/6 |
| Release the transferred 1.00 from A | 12/5/7 | 12/5/7 |
| Reject an excessive request, then post 3.00 reserved plus 4.00 unreserved against A in one batch | 5/2/3 | 5/2/3 |
| Verify the condition and return 1.00 from the original unreserved line | 6/2/4 | 6/2/4 |
| Issue A’s remaining 1.00 reserved and 3.00 unreserved | 2/1/1 | 2/1/1 |
| Confirm installation, handover and reconciliation, record supervisor evidence, then complete A | 2/1/1 | 2/1/1 |
| Cancel B with a reason and release its remaining 1.00 | 2/0/2 | 2/0/2 |
| Return a verified 1.00 against A’s original reserved issue after completion | 3/0/3 | 3/0/3 |
| Switch to stock-only staff and issue 1.00 for an internal workshop purpose | 2/0/2 | 2/0/2 |
| Verify and return that internal issue | 3/0/3 | 3/0/3 |

After the first return, A reconciled to Q=10, G=7, T=1, I=6, S=1, U=3 and D=4. At completion it had G=11, T=1, I=10 and S=0. The historical return produced live G=11, T=2 and I=9. A remained Completed with its original closure at I=10. B remained Cancelled with zero net issues and zero reservations. The second receipt added free stock without allocating it. Reallocation and cancellation evidence link the actors and reservation events, with zero physical movements.

## Original issue #26 piece sequence

The independent material `JM-<tag>P-0` uses an integer unit. Its zero opening has an establishment, opening line, named preparer, distinct approver and durable receipt, with zero physical movements. The job is `FUL-INT-<tag>P`.

| Operator step | Expected H/R/A | Observed H/R/A |
| --- | --- | --- |
| Independently establish zero | 0/0/0 | 0/0/0 |
| Receive 10 | 10/0/10 | 10/0/10 |
| Approve demand 3 and reserve all 3 on activation | 10/3/7 | 10/3/7 |
| Issue the reserved 3 | 7/0/7 | 7/0/7 |
| Return 1 from the original reserved issue | 8/0/8 | 8/0/8 |

The issue depleted its owned reservation. The linked return reduced source capacity from 3 to 2, and reserved stayed zero. The job is Active with Q=3, G=3, T=1, I=2, S=0, U=1 and D=1. Full reservation coverage alone did not permit completion. Completion was eligible at I=3 and became blocked after the return. Separate waste recording is a mandatory unresolved criterion.

## Transaction and permission evidence

The read-only query derives H from signed movements and R from reservation events at each committed receipt. It verifies A, final positions, exact units, opening and receipt provenance, owned consumption, return capacity, draft and approved revisions, closure snapshots, reallocation and attribution. A non-zero exit and the JSON failures identify mismatches. The output retains movement, reservation, posting, disposition, closure, audit and receipt references scoped to the synthetic tag. A reallocation has one source-job audit and paired reservation events. [Reconciliation query](../../tests/e2e/fixtures/gate-2-evidence.sql)

| Risk | Verification |
| --- | --- |
| Stale activation and competing allocation | `jobs.spec.ts` changes reviewed stock and requires fresh confirmation. `JobActivationRuntimeTests` and `JobReservationConcurrencyTests` exercise stale and competing plans under real locks. |
| Concurrent physical issue and mixed rejection | `StockIssueConcurrencyTests.MandatoryTwoConcurrentUnreservedIssuesOfSixFromTenAllowExactlyOne` exercises WF-09. The browser scenario sends a definitively rejected mixed batch and SQL checks its key and missing posting. |
| Failed persistence stage | `JobReservationPersistenceTests` covers activation, reserve, release and reallocation. `StockIssuePersistenceTests`, `StockReturnPersistenceTests` and `JobClosurePersistenceTests` force failures inside the corresponding transaction boundaries. |
| Return capacity and stale closure | The suite commits an intervening return and an intervening release, checks retained input, then confirms each freshly reviewed command. The SQL oracle checks the rejected keys and committed effects. `StockReturnConcurrencyTests` covers simultaneous claims. |
| Lost response and actor scope | The interrupted return stays unknown after a missing status, commits on unchanged retry with a lost response, then replays the original result. Changed payload returns `operation.keyConflict`. Another actor is denied lookup and mutation. SQL finds one receipt, one movement and one disposition for the recovered command. |
| Narrow access and accessible staff UI | The staff spec checks stock-only posting, concealed job data, read-only dispositions, protected routes, friendly labels and copy-only references. It checks confirmation focus and captures responsive layouts. `fulfillment.test.tsx` covers job-only closure, inline validation and loss of scope. `JobClosureAuthorizationTests` and `StockReturnAuthorizationTests` exercise live grant and result boundaries. |

## Executed verification

Local verification used Windows with Docker Linux containers, Docker Engine 29.5.2, Compose 5.1.3, PostgreSQL 18.7, .NET SDK 10.0.404, EF CLI 10.0.15, Node 24.23.0, pnpm 11.9.0 and Playwright 1.65.1. The original checkout used the production Dockerfiles and the real reverse proxy, sessions and CSRF protocol. The CI record in the PR identifies the exact pushed commit and its test merge.

| Commands | Local outcome |
| --- | --- |
| `pnpm --dir frontend install --frozen-lockfile`, `pnpm --dir tests/e2e install --frozen-lockfile`, `pnpm --dir tests/e2e exec playwright install --only-shell chromium` | Passed. |
| `pnpm --dir frontend lint`, `typecheck`, `test`, `build` | All passed, including 107 frontend tests. The first local test run timed out loading the Jobs table under concurrent setup and the unchanged rerun passed. |
| `dotnet restore backend/Inventory.slnx --locked-mode`, `dotnet build backend/Inventory.slnx -c Release --no-restore`, `dotnet test backend/tests/Inventory.UnitTests -c Release --no-build` | Passed with 93 backend unit tests. |
| `dotnet tool restore`, `dotnet ef migrations has-pending-model-changes` with the Infrastructure project, API startup and an explicit local design-time connection | No pending model changes. The disposable browser database applied all 15 real migrations. |
| `node frontend/scripts/generate-api.mjs --check --no-build` | Export and contract checks passed. The 63-operation OpenAPI and generated TypeScript/Zod matched committed files. |
| `dotnet test backend/tests/Inventory.IntegrationTests -c Release --no-build` | The initial Windows run passed 415 of 421 and reported localhost socket errors. The full rerun with `-- xUnit.MaxParallelThreads=2` passed all 421, including migration, contention, rollback and authorization coverage. |
| `pnpm --dir tests/e2e test`, `test:auth-contract`, `test:auth-ui --reporter=list,junit` | One smoke, one generated auth contract and 15 staff browser scenarios passed on the disposable stack. The four fulfillment cases also passed together in a targeted run. |
| `gate-1-evidence.sql`, `gate-2-evidence.sql` with the same database and synthetic tags | Gate 1 committed successfully. Gate 2 passed all 164 assertions, including 31 checkpoints, 22 readiness checks and 60 audit/receipt checks. The fresh Gate 2 tag was `23454D`. |

The work extended the verification and evidence harness against the baseline application.

## Reproduce and retain evidence

Follow the existing runbook through smoke, generated-client authentication and bootstrap of a fresh disposable `ims_e2e_ui` database. Use synthetic credentials and keep that database running through both SQL checks. [CI and browser runbook](../../.github/workflows/README.md)

~~~bash
export IMS_E2E_GATE1_TAG="$(openssl rand -hex 3 | tr '[:lower:]' '[:upper:]')"
export IMS_E2E_GATE2_TAG="$(openssl rand -hex 3 | tr '[:lower:]' '[:upper:]')"
export IMS_E2E_GATE2_EVIDENCE_DIR="$(mktemp -d)"
export PLAYWRIGHT_JUNIT_OUTPUT_FILE="$IMS_E2E_GATE2_EVIDENCE_DIR/browser-ui.xml"
pnpm --dir tests/e2e test:auth-ui --reporter=list,junit

# Use ims_compose for the same running disposable stack.
set -o pipefail
ims_compose exec -T postgres psql -X -U ims_admin -d ims_e2e_ui -v gate1_tag="$IMS_E2E_GATE1_TAG" \
  < tests/e2e/fixtures/gate-1-evidence.sql | tee "$IMS_E2E_GATE2_EVIDENCE_DIR/gate1-postgresql.txt"
gate2="$IMS_E2E_GATE2_EVIDENCE_DIR"
ims_compose exec -T postgres psql -qXAt -U ims_admin -d ims_e2e_ui \
  -v gate2_tag="$IMS_E2E_GATE2_TAG" \
  -v rejected_issue_key="$(jq -er .rejected "$gate2/mixed-issue-keys.json")" \
  -v rejected_return_key="$(jq -er .rejected "$gate2/return-keys.json")" \
  -v rejected_closure_key="$(jq -er .rejected "$gate2/closure-keys.json")" \
  -v replayed_return_key="$(jq -er .replayed "$gate2/return-keys.json")" \
  < tests/e2e/fixtures/gate-2-evidence.sql > "$gate2/postgresql.json"
jq '{scope,status,runTag,migrations,checkCounts,failures}' "$gate2/postgresql.json"
~~~

GitHub Actions uploads `ims-026-supported-workflow-evidence` with the browser report, the tested synthetic operation keys and `postgresql.json`. The `ims-026-visual-review` and `ims-025-visual-review` artifacts show stock, immutable drafts, allocation, active reservations, mixed issue review and result, disposition history, completion, cancellation and historical return. They include desktop, tablet and mobile recovery. Local captures sit under `tests/e2e/test-results/`. The existing artifacts also include the Gate 1 SQL and backend test reports.

## Demonstration for IS3200

1. Open the verified balance and explain physical stock, reserved commitments and stock still available for another job.
2. Open the two draft revisions and approve the partial allocation. Show job B’s shortage and its allocation after the later receipt.
3. Reserve, reallocate and post the mixed issue. Follow a returned piece to its original issue and compare disposition capacity.
4. Confirm A’s handover and cancel B. Show the released reservation. Compare A’s original closure with its current history after the later return. Use the piece job to show why 2 of 3 net issued blocks completion.
5. Use the recovery screenshot and the linked SQL evidence to show how the same operation can be confirmed with one receipt and movement.

The demonstration establishes visibility of commitments, shortage detection, traceable usage and returns, attributable closure and duplicate prevention in the tested workflows. Business KPI measurements are pending. For UAT, compare task time for representative jobs, reconcile against independently counted stock and record manual corrections and repeat submissions under both workflows.

## Gate outcome and next work

Supported engineering verification covers routine job fulfillment and database reconciliation. **Full Gate 2 acceptance is BLOCKED.** WF-03 and AT-04 require separate post-issue waste and the approved in-stock write-off path. Q-06 and IMS-028 must settle authority, independence, thresholds and compensations before implementation can satisfy those criteria. Q-03e and Q-03f company role projections and audit visibility still need acceptance. Exceptional settlement, replacements, overruns and exceptional closure follow IMS-028/030. Q-09c printing remains a conditional increment. Company UAT and operational adoption are pending.

IMS-027 is the next independent development issue. Its dependencies IMS-014 and IMS-015 are closed. Capture the observed physical version, use a separate Director decision and stage any approved adjustment under the transaction kernel. IMS-028 depends on IMS-027 and should account for its count and adjustment contracts before agreeing waste, compensation and exception behavior. [IMS-027](https://github.com/shutter2000-digital/inventory-management-system/issues/27) · [IMS-028](https://github.com/shutter2000-digital/inventory-management-system/issues/28) · [Company decisions](../requirements/company-validation.md)
