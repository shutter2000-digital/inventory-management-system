# IMS-031 count and adjustment verification

Increment A covers physical count, adjustment request, independent review and historical evidence on the merged IMS-027 API. It traces UI-14/15, UX-T11–13 and UC-05 to FR-REC-01–04 and BR-03/10. The in-stock write-off and post-issue waste screens use the reviewed IMS-022 backend. The remaining correction and job-exception screens depend on reviewed IMS-029/030 contracts and applicable company decisions. [Issue #31](https://github.com/shutter2000-digital/inventory-management-system/issues/31) · [IMS-027 backend](../adr/026-stock-counts-and-independent-adjustments.md) · [Staff routes](../../frontend/README.md#counts-and-adjustments-ims-031-increment-a)

## Browser and PostgreSQL evidence

The Playwright scenarios use the built application, same-origin API and the disposable `ims_e2e_ui` database. Dedicated synthetic reconciliation accounts use the existing role bundles and sign in through the application. Their browser sessions have their own account rate-limit buckets. Quantities below are on hand, reserved and available, in the material’s own unit.

| Scenario | Expected record and balance |
| --- | --- |
| A · Positive adjustment | Observe 12 against 10/0/10. The count and request preserve 10/0/10. The requester holding both grants cannot decide. A distinct reviewer posts +2, reaching 12/0/12 with exactly one adjustment movement. |
| B · Reservation conflict | Observe 4 against 12/5/7. A request for −8 remains pending after an independent approval fails for reserved stock. An authorized release of 2 reaches 12/3/9 and preserves the physical count version. Approval then reaches 4/3/1 with one −8 movement. A separate material and job keep their original 3/1/2 balance and allocation history. |
| C · Stale observation | Observe 5 against 6/0/6. A verified receipt and a non-job issue offset to 6/0/6 but advance the physical version. Approval fails as stale. A separate rejection records the decision and leaves the count and balance intact. |
| D · Matching stock and verified zero | At 4/0/4, record 4 as a matching count and 0 as a genuine observation. Both are evidence only. The verified zero preserves a 1,000-character note and wraps it on mobile. |
| E and F · Decimal and recovery | Observe 9.75 against 10.50/2.00/8.50. The independent −0.75 approval commits, but its first response is interrupted. Authorized status and replay confirm the original request. The balance is 9.75/2.00/7.75 and the decision, receipt and movement each occur once. A changed payload conflicts and a different actor cannot recover the approval. Request and decision confirmation fit the mobile viewport with 1,000-character reasons. |

The read-only SQL checks exact stored count and decision fields, per-scenario cardinality, physical and reservation ledgers, posting and movement linkage, decision independence, successful action audit and receipt links, failed attempts, replay, and immutability guards. Its expected quantities are fixed in SQL. Existing IMS-027 integration tests exercise the database write boundaries, contention and rollback. [Browser scenarios](../../tests/e2e/reconciliation.spec.ts) · [Read-only SQL](../../tests/e2e/fixtures/reconciliation-evidence.sql)

## Reproduce the focused evidence

Use the pinned toolchain and disposable same-origin staff stack from the browser guide. Keep the normal IMS-018 and IMS-026 tests and evidence in the full run. [Browser setup](../../.github/workflows/README.md#reproduce-browser-checks-locally)

```sh
pnpm --dir frontend install --frozen-lockfile
pnpm --dir tests/e2e install --frozen-lockfile
export IMS_E2E_RECONCILIATION_TAG="$(openssl rand -hex 3 | tr '[:lower:]' '[:upper:]')"
export IMS_E2E_RECONCILIATION_EVIDENCE_DIR="$(mktemp -d)"
reconciliation="$IMS_E2E_RECONCILIATION_EVIDENCE_DIR"
PLAYWRIGHT_JUNIT_OUTPUT_FILE="$reconciliation/browser-ui.xml" \
  pnpm --dir tests/e2e test:auth-ui reconciliation.spec.ts --reporter=list,junit
ims_compose exec -T postgres psql -qXAt -U ims_admin -d ims_e2e_ui \
  -v reconciliation_tag="$IMS_E2E_RECONCILIATION_TAG" \
  -v self_key="$(jq -er .self "$reconciliation/positive-keys.json")" \
  -v reservation_conflict_key="$(jq -er .conflict "$reconciliation/reserved-keys.json")" \
  -v stale_key="$(jq -er .stale "$reconciliation/stale-keys.json")" \
  -v replay_key="$(jq -er .replay "$reconciliation/decimal-keys.json")" \
  < tests/e2e/fixtures/reconciliation-evidence.sql > "$reconciliation/postgresql.json"
jq '{scope,status,runTag,assertions,balances,failures}' "$reconciliation/postgresql.json"
```

CI retains the combined staff browser report, applied synthetic operation keys and PostgreSQL JSON in `ims-031-reconciliation-evidence`. The seven synthetic views are captured under `tests/e2e/test-results/ims-031-visual/` and retained in `ims-031-visual-review`. The views cover count entry, recorded discrepancy, pending queue, mobile approval, reservation conflict, posting evidence and stale rejection.

## Executed verification

Local checks used Node 24.23.0, pnpm 11.9.0 and .NET SDK 10.0.404.

| Command or check | Result |
| --- | --- |
| `pnpm --dir frontend install --frozen-lockfile` and `pnpm --dir tests/e2e install --frozen-lockfile` | Both installs passed. |
| `pnpm --dir frontend lint`, `typecheck`, `test` and `build` | Lint, strict TypeScript and the production build passed. All 142 Vitest tests passed, including 13 reconciliation tests. |
| `dotnet restore backend/Inventory.slnx --locked-mode` and `dotnet build backend/Inventory.slnx --configuration Release --no-restore` | Both passed. |
| `dotnet test backend/tests/Inventory.UnitTests/Inventory.UnitTests.csproj --configuration Release --no-build` | All 124 unit tests passed. |
| `node frontend/scripts/generate-api.mjs --check --no-build` | Both contract checks passed. The OpenAPI contract still has 73 operations and the generated TypeScript and Zod match. |
| `pnpm --dir tests/e2e test:auth-ui reconciliation.spec.ts` and `psql` with `reconciliation-evidence.sql` | All five browser tests and 53 SQL assertions passed. The verification retained the seven synthetic screenshots. |
| `pnpm --dir tests/e2e test:auth-ui` and `psql` with the Gate 1, Gate 2 and reconciliation SQL files | All 21 staff browser tests passed in one session. Gate 1 reconciliation passed, along with 164 supported Gate 2 assertions and 53 IMS-031 assertions. |

The local browser checks used the production frontend build through a loopback Vite preview proxy, ASP.NET Core and a disposable native PostgreSQL 18.1 database. Windows could not open the `dockerDesktopLinuxEngine` named pipe. The full PostgreSQL integration and Compose suites use the standard GitHub CI jobs. [CI configuration](../../.github/workflows/ci.yaml)

## IS3200 demonstration

1. Open Counts and observe 12 against the synthetic stock balance of 10. Show the saved +2 discrepancy and the unchanged current stock.
2. Request the exact adjustment with a reason. Show the pending review and the independence requirement for the requester.
3. Switch to the authorized reviewer. Compare recorded evidence and current stock, approve, and follow the posting to its movement and audit references.
4. Show the negative scenario with reservations. Approval remains pending until the existing job workflow releases the necessary allocation. Show the stale scenario and its history after independent rejection.

This demonstrates traceable discrepancy recording, independent accountability, protection of reserved materials, and exact stock reconciliation.

Issue #31 remains open for the dependent correction, waste, write-off, replacement, overrun and exceptional job decision screens. The Q-03 company role decision and Q06-D1–D7 exception and correction decisions remain outstanding. [Company decisions](../requirements/company-validation.md) · [Q-06 decision record](../requirements/ims-028-company-decisions.md)

## In-stock write-off screens

The synthetic operator submits an inspection from **Stock write-offs**. Playwright checks that submission leaves on-hand stock unchanged. A staff account without the appointment is denied the detail route. A synthetic Director approves from a 390-pixel mobile viewport and verifies the resulting physical deduction and posting. An independent case changes the stock after submission, blocks stale approval, rejects the request without another movement, and opens the linked fresh inspection form.

Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` using the disposable PostgreSQL UI database and the existing appointment fixture. This scenario covers in-stock write-off screens.

## Post-issue waste screens

The browser scenario opens an ordinary job issue with an existing reusable return, checks that the form rejects a quantity above the remaining disposition capacity, and submits two valid requests against the same reviewed source. A synthetic Director approves one request on a 390-pixel mobile viewport. The approved disposition reduces remaining capacity while the physical balance and revision stay unchanged. The other request becomes stale and can be rejected without a disposition effect. The original requester can open a linked fresh verification after rejection. A staff account without the waste appointment cannot open request evidence.

Use the same `stock-controls.spec.ts` command and disposable PostgreSQL appointment fixture as the write-off workflow.

## Receipt correction screens (C1)

Start from a posted receipt movement and select **Request receipt correction**. Check the receipt quantity, remaining uncorrected quantity, and current availability. Record the delivery and physical reconciliation references before submitting. The request appears in **Receipt corrections**. An appointed Director can independently review the evidence, approve the deduction, or reject the request. The decision links to the original receipt and any correction posting. Evidence references remain scoped to the authorized request view.

Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` against the disposable PostgreSQL UI database. The C1 scenario checks quantity limits, requester access, unauthorized detail access, mobile approval, preservation of the original receipt, and rejection of a stale request without a second stock change.

The local disposable PostgreSQL run passed all six stock-control browser tests. The C1 approval changed on-hand stock from 8 to 6, preserved the recorded receipt of 8, and left the physical revision unchanged on subsequent rejection.

C1 covers a deduction against one original receipt movement. A later stock deduction can prevent attribution, and a changed review basis requires fresh verification. The job and other correction variants remain outside this screen.

## Job requirement reduction screens

The Factory Manager opens an active job, selects a requirement, and submits a positive reduced quantity that covers recorded net issues and outstanding reservations. The form presents the current BOM revision, exact material precision and commitments. The evidence page provides a link for the appointed Director. The Director reviews the recorded quantities and evidence, then approves or rejects. Approval links to the new BOM, and a stale request can be rejected after the first decision. The deployed API currently exposes individual request reads, so the review starts from a request link.

Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` against the disposable PostgreSQL UI database. The reduction scenario tests precision, scope confirmation, recovery after a lost submission response, unauthorized evidence access, mobile approval, original and resulting revisions, and stale rejection. Reservation releases use the existing reservation workflow before submitting a fresh request.

The local run passed all seven stock-control browser tests. The reduction scenario recovered the second request after the response was dropped, approved the first from a 390-pixel viewport, and verified the original quantity of 3 and the approved quantity of 2.25 in separate BOM revisions. Rejection of the stale request preserved revision 3.

## Waste replacement screens

An authorized requester starts from an approved waste disposition, reviews unused source quantity, remaining usable demand and current available stock, and submits a quantity with a reason. An appointed Director opens the shared link, reviews the exact issue and approves or rejects. The decision links to the committed posting and movement. A stale request can be rejected. The existing API provides individual request reads and the review starts from a request link.

Run `pnpm --dir tests/e2e test:auth-ui stock-controls.spec.ts` against the disposable PostgreSQL UI database. The replacement scenario verifies capacity validation, denial of unauthorized access, mobile approval, the resulting issue, stale rejection, and the original and current BOM revisions.

All eight stock-control browser scenarios passed locally. The replacement scenario posted one unit from a 390-pixel viewport, brought available stock from 5 to 4, preserved both BOM revision pointers, and recorded rejection of the stale request with no second issue.
