# IMS-022 controlled write-off and post-issue waste verification

Base `59a82505ad25482de908cc7386c08d731cf7ebd5` includes IMS-027/028 and the IMS-031 count and adjustment increment. The project owner reported approval of the conservative Q06-D1–D7 choices. IMS-022 implements D1 and D2. This evidence traces FR-STK-05/06, BR-05/06, API-T11, WF-03 and AT-04. [Decision record](../requirements/ims-028-company-decisions.md#response-record) · [Technical decision](../adr/029-controlled-write-off-and-post-issue-waste.md)

## Runtime and authority

| Path below `/api/v1/stock` | Operations |
| --- | --- |
| `/write-off-requests` | Own history or scoped reviewer queue and exact damage request |
| `/write-off-requests/{id}` with `/approve` and `/reject` | Detail and independent decision |
| `/post-issue-waste-requests` | Own history or scoped reviewer queue and exact source-linked request |
| `/post-issue-waste-requests/contexts/{issueMovementId}` | Ordinary job source, effective dispositions, historical unit and current source review token |
| `/post-issue-waste-requests/{id}` with `/approve` and `/reject` | Detail and independent decision |

Requests and decisions require the family appointment and applicable standard stock grants. Waste also requires `jobs.read`. A Director decision requires the separate `controls.director.decide` appointment, `stock.waste.post`, and an actor distinct from the recorded requester. Existing base bundles grant none of the new appointment capabilities. A privileged reviewer can see the queue. A requester can see their own records while holding their current scoped grant. Ordinary movement and source disposition history carries the approved result without the private inspection or decision evidence.

The migration creates two typed request tables, two immutable decision tables and `identity.stock_control_appointments`. The latter is read-only for `ims_runtime`. A reviewed operator can record a grant with the actual named account and authority reference using separate credentials. Revocation records an attributable reference and advances authorization state. No company accounts are provisioned by this change. The disposable browser fixture gives explicitly named synthetic staff the existing base roles and approved test appointments.

## Stock and closure evidence

- At H/R/A 8/2/6, the submitted deduction of 1 preserves the balance until approval. One approved negative movement reaches 7/2/5. A deduction of 7 receives an availability conflict. A separately authorized release changes the reviewed position and calls for a fresh request. A reviewer can reject the outdated one.
- After verified zero opening, receive 10, reserve 3, issue 3, then return 1. H/R/A is 8/0/8 and source capacity is 2. Approving one waste unit leaves both stock versions and H/R/A unchanged. Source capacity falls to 1, the excess return of 2 conflicts and gross-minus-reusable-return net issued stays at 2.
- At full net issue against approved demand, approved waste changes the closure review basis and creates an independent material-settlement blocker for ordinary completion and cancellation. The existing authorized job, return and movement reads explain the underlying evidence.

The read-only SQL derives positions, reservation sums, original source quantities, decision and result cardinality, audit and receipt links, and identities independently. Compensation, replacement, overrun, exceptional settlement and terminal or non-job waste are follow-on scopes.

## Verification and reproduction

Use the pinned locked build and contract tools from the repository root. [Backend commands](../../backend/README.md#tests-and-troubleshooting) · [Browser setup](../../.github/workflows/README.md#reproduce-browser-checks-locally)

```sh
dotnet restore backend/Inventory.slnx --locked-mode
dotnet build backend/Inventory.slnx -c Release --no-restore
dotnet test backend/Inventory.slnx -c Release --no-build
node frontend/scripts/generate-api.mjs --check --no-build
pnpm --dir frontend lint
pnpm --dir frontend typecheck
pnpm --dir frontend test
pnpm --dir frontend build
pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts
```

The locked restore and Release build passed locally. All 124 unit tests and 142 frontend tests passed. Generated contract checks passed for 84 live operations and EF reported no pending model changes. Windows could not connect to the local Linux Docker engine, so local integration verification ran against disposable native PostgreSQL 18.1. A fresh database applied all 18 migrations and accepted a second migration command. A populated predecessor upgrade preserved historical reusable returns, closure evidence and durable replay, accepted repeated migration SQL and refused a downgrade that would discard controlled disposition evidence.

All 27 focused integration cases passed, including nine deterministic contention cases and eleven injected rollback cases with same-key recovery. The full 23-scenario staff browser suite passed, including both stock-control scenarios. Gate 1 reconciliation, all 164 supported Gate 2 assertions, all 53 IMS-031 assertions and all 13 new IMS-022 assertions passed on the same database. CI uses the standard Compose and Testcontainers suites. The review PR records exact branch and CI evidence.

The standard staff CI job runs the two focused scenarios with the existing staff suite and preserves Gate 1, supported Gate 2 and IMS-031 reconciliation. It runs `tests/e2e/fixtures/stock-controls-evidence.sql` against the same disposable PostgreSQL instance before teardown. The `ims-022-stock-control-evidence` artifact holds the tagged operation keys, browser results and SQL JSON. [Browser checks](../../tests/e2e/stock-controls.spec.ts) · [SQL checks](../../tests/e2e/fixtures/stock-controls-evidence.sql)

## IMS-031 handoff

Use shadcn and the existing staff operation store for exact damage and source-linked waste requests, the reviewer queue and explicit approve/reject confirmation. Show submitted quantities, current review context, request and decision evidence, and the blocked or committed result. Resolve allocation conflicts in the existing job workflow and offer rejection and a fresh request after stale stock evidence. Show shared remaining capacity and the post-issue settlement blocker. Keep request evidence scoped, recover with the original operation key, and link authorized postings, movements and disposition history.

The backend contract and compatibility screens supply engineering evidence. The complete staff request-and-decision walkthrough, related exceptional settlement, named company provisioning and formal UAT remain separate Gate 2 acceptance conditions.
