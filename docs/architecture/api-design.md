# IMS — REST API Design

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Implemented Gate 1 contract and proposed company-aligned extensions

**Canonical path:** `docs/architecture/api-design.md`  
**Authority:** [SRS](../requirements/SRS.md) · [Business rules](../requirements/business-rules.md) · [Roles and permissions](../requirements/roles-and-permissions.md) · [Use cases](../requirements/use-cases.md) · [System architecture](system-architecture.md) · [Domain model](domain-model.md) · [Database design](database-design.md)

## 1. Purpose and scope

This document describes the HTTP boundary for the responsive internal IMS. The generated [OpenAPI contract](openapi.json) defines available routes. Future routes, DTOs and approval interactions here remain design. Use the [company decision register](../requirements/company-validation.md) for confirmed scope and open company policies. Examples are synthetic.

The API is organized by business capability within the modular monolith. It exposes commands for stock posting and workflow transitions rather than writable ledger, projection or audit CRUD. The public website and CRM toolkit do not call these APIs in the MVP. No customer/supplier login, accounting, automatic procurement, native mobile client, offline sync, serial/batch tracking or multi-location stock is included. Optional requirements retain their SRS priorities.

## 2. Transport conventions

| Concern | Contract |
|---|---|
| Base path | `/api/v1`; routes below are relative to this path unless stated |
| Transport | HTTPS in production; same-origin SPA and API; local development via Vite proxy |
| Serialization | JSON, UTF-8, camelCase, explicitly documented enum strings (lowerCamelCase) |
| Identifiers | UUID strings; server assigns resource IDs; client generates unpredictable operation UUIDs |
| Quantity | Exact decimal string. Generic input supports up to six places, constrained by configured material scale. Company continuous measurements use at most two places and count-based units normally whole quantities (Q-01). |
| Versions | Nonnegative integer strings (64-bit values), e.g. `"42"`; treated as opaque revision tokens |
| Dates | `YYYY-MM-DD` for business dates (Asia/Colombo); UTC RFC 3339 instant for timestamps |
| Nullability | Optional absent fields mean not supplied; explicit `null` clears only declared nullable master-data fields; POST/PUT schemas specify required fields |
| Response | Resource or typed result on success; `application/problem+json` on failure; no global success wrapper |
| Cache | `Cache-Control: no-store` for authenticated and credential-related responses |
| API docs | ASP.NET Core OpenAPI, explicit operation IDs, schema types, response codes, cookie/CSRF/idempotency requirements |

Reject nonfinite, exponent-form, whitespace-containing, out-of-range or over-precision quantity inputs. Derive actor, approval identity, status transitions and committed balances on the server. Keep the implemented receipt and manual opening limits of 100 lines and 128 KiB. New receipts must use the current Colombo date. Opening observation date is evidence. Q-12 requires review before any backdated command, effective date transport or occurrence timestamp is extended.

### 2.1 HTTP methods and version checks

GET reads permitted records. POST creates records or executes explicit commands. PUT replaces declared editable fields with version guards. Archive and terminal transitions use explicit commands. Standard stale revision conflicts are 409. Normal stock postings check current state under locks. Counts capture physical revision at observation. Proposed job preparation references a stable job/material and the current requirement version.

### 2.2 List queries

Default `page=1&pageSize=25`, maximum `pageSize=100`; `page` must be positive. Propose maximum offset 100,000 rows; require narrower filters beyond this. Lists return `{ items, page, pageSize, totalCount }`; count and rows use the same authorized filters, preferably a consistent read snapshot. Document that offset paging can shift with new commits between requests. History default order `recordedAt desc, id desc`; catalogue `name asc, id asc`; other endpoints define stable sort keys with ID tiebreaker. Use an allowlist for `sort`, `direction`, filters and search fields; no arbitrary query expressions. `search` max 128 chars; normalize according to domain rules. `fromDate` and `toDate` are inclusive business dates; require ordered bounds and apply a bounded history window (proposed 366 days) for report/export queries. Convert recorded-time filters explicitly if offered; never confuse them with effective date. All filters and counts must respect visibility. Export uses same filters and scope, not the current page unless explicitly requested; cap export size and reject oversized requests rather than truncate silently.

## 3. Authentication and authorization

IMS-007 uses ASP.NET Core Identity, server-validated sessions and host-only Secure, HttpOnly, SameSite=Lax production cookies. All authentication responses use `Cache-Control: no-store`. GET `/auth/csrf` sets the antiforgery cookie and returns a request token. Send `X-CSRF-Token` with login, logout and password change. Fetch a new token after successful sign-in, sign-out or password change. Invalid or absent tokens on eligible unsafe requests yield 400 `csrf.invalid`. The API returns JSON Problems for 401 and 403. Session validation loads current account status, authorization version and roles. Mandatory password change limits a session to CSRF bootstrap, self-summary, password change and logout. Other authenticated application operations yield 403 `auth.passwordChangeRequired`. See the proposed lifetimes and security settings in [ADR-010](../adr/010-staff-authentication.md).

| Method and path | Access / request | Success |
|---|---|---|
| GET `/auth/csrf` | Anonymous or authenticated | 200 `{ requestToken }` |
| POST `/auth/login` | CSRF and `{ username, password }` | 200 `SessionDto` and new session cookie. Generic 401 for denied credentials or 429 for rate limiting. |
| GET `/auth/me` | Authenticated | 200 `SessionDto` |
| POST `/auth/logout` | Current session and CSRF | 204. Revoke the current session and clear authentication and antiforgery cookies. |
| POST `/auth/change-password` | Current session, CSRF and `{ currentPassword, newPassword }` | 200 `{ requiresSignIn: true }`. Revoke all account sessions and clear cookies. |
| POST `/auth/complete-recovery` | Future approved one-time enrollment or reset token | Deferred. Until the IMS-032 issuance, delivery and consumption contract is reviewed, this route is unavailable. |
| GET `/users`, `/users/{id}` | `users.read` | Implemented IMS-032 read slice: bounded account page or account metadata; never credential data |
| POST `/users` | `users.read` + `users.create`; `{ username, displayName, reason }` | 201 inactive account without roles or credentials |
| POST `/users/{id}/set-status` | `users.read` + `users.status.manage`; `{ isActive, reason, expectedVersion }` | 200 updated summary. Activation requires an existing credential. |
| PUT `/users/{id}/roles` | `users.read` + `users.roles.assign`; `{ roleCodes, reason, authorizationReference?, expectedVersion }` | 200 updated summary. Planned. Role editing remains disabled pending approved authority and evidence. The proposed request replaces the full role set. |
| POST `/users/{id}/password-reset` | `users.password.reset`; `{ reason, authorizationReference }` | 200 `{ status: "initiated" }`; no token/password in response |
| GET `/roles` | `users.roles.assign` OR `users.read` | Implemented read-only Gate 1 role catalogue; no grant operation |

`SessionDto` is `{ userId, username, displayName, roles: string[], permissions: string[], mustChangePassword: boolean }`. The stable role codes are `MANAGEMENT_APPROVER`, `FACTORY_MANAGER`, `STAFF_VIEWER`, `OPERATIONAL_VIEWER` and `SYSTEM_ADMIN`. Login and `/auth/me` return the sorted, deduplicated union of the current predefined role mappings. Sessions with `mustChangePassword` return an empty permission list. Clients use the list for presentation. Requests still require server authorization, including checks for resource scope and independent approval. [Canonical matrix](../requirements/roles-and-permissions.md)

For the company target, plan a narrowly granted Storekeeper scope and a Supervisor allocation/availability projection. Future scoped supplier selection and operation result visibility must work without extending the standard history and contact grants. Clear scoped UI state on shared-device sign-out. Business audit is proposed Management-only while Q-03/Q-09 is unresolved. Audit retrieval is planned.

The `UserDto` is `{ id, username, displayName, isActive, roleCodes, mustChangePassword, version, createdAt, updatedAt }`. It excludes email, phone, password hashes, Identity stamps, lockout details and session/recovery secrets. `version` is the existing authorization version transported as a decimal integer string and used by status writes. Role codes are sorted ordinally. Times are recorded UTC instants.

`ListStaffAccounts` accepts `page` (default 1), `pageSize` (default 25, maximum 100, maximum offset 100,000), `search` (at most 128 characters with no control characters; trimmed literal case-insensitive username/display-name match), `sort=username|displayName` (default username), `direction=asc|desc` (default asc), and `active=true|false` (omitted includes both). Sort uses PostgreSQL C collation and ascending UUID ties. Count, rows and memberships use one Repeatable Read snapshot. Return `{ items, page, pageSize, totalCount }`; an empty page is successful. Reject repeated/unknown parameters and invalid bounds with 400 `request.invalid`.

`GetStaffAccount` requires a nonempty canonical UUID and no query parameters: malformed IDs return 400; missing accounts return 404 `resource.notFound`. Inactive accounts remain visible to an authorized administrator. `ListStaffRoles` accepts no parameters and returns an ordinally sorted array of `{ code, displayName, permissions }` from the existing persisted five bundles; permission keys are sorted. This is the Gate 1 catalogue, not approval to provision unresolved Storekeeper/Supervisor roles. All three reads require current permissions and reject mandatory-password-change sessions. Responses use `Cache-Control: no-store` and do not require CSRF or an operation key.

The two live account writes require CSRF and the actor-scoped `Idempotency-Key`. A committed command stores the original safe response and an account reference for status lookup, together with a security audit event. Replays and status lookup require current grants. Status changes check the expected authorization version, return `409 resource.staleVersion` on a mismatch, and revoke the affected account?s sessions after an effective change. Self-deactivation and deactivation of the last active administrator with a credential are refused. Role edits, credential enrollment and recovery delivery are unavailable pending the approved procedures. [Account administration decisions](../requirements/ims-032-account-administration.md)

Each business route explicitly declares its permission policy. Multiple permissions listed with `+` are AND, and `OR` declares alternatives. A matched route without an approved declaration fails closed. Unsafe registered routes require `X-CSRF-Token`. Self-service requires an active session, subject to the password-change restriction. Check resource scope before disclosure, including idempotency recovery, counts, report totals and exports. Return `resource.notFound` for intentionally undisclosed resources. The authorization guard supplies `approval.selfApproval` and `users.privilegeChangeDenied` for the corresponding 403 outcomes. Business-state conflicts retain their documented 409 or 422 responses.

## 4. Mutation integrity and recovery

### 4.1 Idempotency contract

All non-credential business mutations and account administration writes use `Idempotency-Key: <uuid>` (including counts, reservations, draft creation, closure, approval/rejection and optional import commit). Credential lifecycle endpoints are intentionally separate and not replayed automatically; reload current session/account after ambiguous credential result. Bootstrap/reset completion tokens are single-use. The server rejects missing/invalid keys for required commands with 400 `operation.keyRequired` or `operation.invalidKey`. Use durable unique `(actor_id, client_operation_id)` in `control.operation_receipts`. Canonical fingerprint contains operation ID/name, API version, normalized route parameters and validated payload with sorted object keys, normalized exact decimals/dates/UUIDs, explicit defaults and preserved array order. Resolve effective date deterministically from the original committed outcome on replay when omitted; do not reject a valid retry just because the server date changed. Exclude CSRF token, session ID and trace ID. Hash canonical UTF-8 payload using SHA-256; do not store raw credentials or sensitive request bodies. Define fingerprint algorithm version and keep it compatible for retained receipts.

Identical replay returns original status/body and Location, with `Idempotency-Replayed: true`, after checking current authorization and allowed response scope. Reuse with changed operation or payload yields 409 `operation.keyConflict`. A response stored for replay may contain historical committed quantities, not the current balances. If current access no longer permits original outcome, deny replay; never leak saved details. Only committed successful commands create durable success receipts; a rolled-back attempt can retry. Claim receipt and write business effects in the same transaction, handle unique races without continuing failed PostgreSQL transaction. Retain keys for the associated record lifetime or explicitly approved replay horizon; never silently recycle a key.

The catalogue uses the shared committed receipt and replay mechanism. IMS-014 adds actor-scoped recovery and preserves the existing catalogue fingerprint and response formats. For an omitted effective date, fingerprint the explicit null and resolve Colombo's current date only when executing a newly claimed operation. A same-key replay uses the originally committed date. [Transaction kernel ADR](../adr/015-stock-transaction-kernel.md)

GET `/operations/{clientOperationId}` — authenticated actor only, and current permission and visibility for original operation; 200 `{ operationId, operation, status: "committed", committedAt, resultReferences }`. 404 is intentionally indistinguishable between absent and not visible, and **does not prove** an in-flight attempt has failed. Never expose another actor's operation or raw fingerprint. Client retains key and unchanged payload for retry during uncertain outcome; session-scoped recovery metadata may retain ID/action but no sensitive data in browser persistent storage. If payload lost, review operation/history and reconcile with staff before posting again. Do not generate fresh ID on timeout, 503 or interrupted connection. New ID only for a deliberate new or revised operation after resolving previous outcome.

The registered operation ID is `GetOperationStatus`. The read returns the client operation UUID and safe `{ type, id }` references. The original status, body and Location remain available on authorized same-key replay. The current session uses its normal cookie, including the first-password-change restriction. Invalid UUIDs return `request.invalid` with 400. A stale or suppressed operation remains indistinguishable from a missing one. Recovery responses use `Cache-Control: no-store`.

```mermaid
sequenceDiagram
    participant UI as SPA
    participant API
    participant App as Application
    participant DB as PostgreSQL
    UI->>API: POST + CSRF + Idempotency-Key
    API->>App: Authenticated actor + validated DTO
    App->>DB: Begin; lock and revalidate actor; claim key
    alt Identical authorized committed replay
        DB-->>App: Stored committed outcome
        App-->>UI: Original response (replayed)
    else Valid new operation
        App->>DB: Lock jobs and affected positions; validate and write
        App->>DB: Save audit and receipt; commit
        App-->>UI: Committed result
    else Invalid or conflicting
        App->>DB: Rollback
        App-->>UI: Problem Details
    end
```

### 4.2 Transaction results and locking

Use the database lock protocol (job IDs then material positions in canonical order, then dependent records; account/admin locking as applicable). Validate all lines together, aggregate repeated material demand, re-read current state, commit all or none. Never partially accept valid lines, automatically lower quantity or write audit success before commit. All stock-related commands return `OperationResultDto`: `{ operationId, committedAt, postingId: UUID|null, movementIds: UUID[], reservationEventIds: UUID[], dispositionIds: UUID[], affectedJobs: UUID[], balances: StockBalanceDto[], resultReferences: [{ type, id }] }`. Commands without physical changes use null postingId and empty movementIds. Master-data/user/draft create/update returns the relevant resource (receipt records original result). Count and request creation returns observation/request DTO. Decision responses contain updated request plus `result: OperationResultDto` for approval, null for rejection. Use DTO allowlists for role-scoped result data.

## 5. Catalogue, suppliers and stock reads

| Method and path | Permission | Body / purpose |
|---|---|---|
| GET `/materials` | `materials.read` | Search by name/code. Full callers may filter by `categoryId`, `active` and `openingStatus`. Restricted callers see active lookup rows only. |
| GET `/materials/{id}` | `materials.read` | Full-scope read by UUID. Returns 404 for restricted callers. |
| GET `/materials/lookup?code={code}` | `materials.read` | Active material by normalized code. Returns the restricted projection to all callers. |
| POST `/materials` | `materials.create` | MaterialWriteDto. Creates one pending position atomically. |
| PUT `/materials/{id}` | `materials.update` | MaterialWriteDto + expectedVersion; guard unit/precision history |
| POST `/materials/{id}/archive` | `materials.archive` | `{ reason, expectedVersion }`; no nonzero stock/reservations/unresolved transactions |
| GET `/categories`, `/units` | `materials.read` OR `catalogue.configure` | Approved options; restricted fields for OV |
| GET `/categories/{id}`, `/units/{id}` | `materials.read` OR `catalogue.configure` | Full-scope read by UUID. Returns 404 for restricted callers. |
| POST `/categories`, `/units` | `catalogue.configure` | `{ code, name }` or `{ code, name, symbol, precision }` |
| PUT `/categories/{id}`, `/units/{id}` | `catalogue.configure` | Editable metadata with required `expectedVersion`. Used unit meaning is immutable. |
| POST `/categories/{id}/archive`, `/units/{id}/archive` | `catalogue.configure` | `{ reason, expectedVersion }`; block incompatible active references |
| GET `/suppliers`, `/suppliers/{id}` | `suppliers.read` | Literal name/code search and active filter on list. Authorized detail includes archived suppliers. |
| POST `/suppliers` | `suppliers.create` + supplier detail scope | SupplierWriteDto |
| PUT `/suppliers/{id}` | Supplier detail scope, including `suppliers.update` | SupplierWriteDto + string `expectedVersion` |
| POST `/suppliers/{id}/archive` | `suppliers.archive` + supplier detail scope | `{ reason, expectedVersion }` |
| GET `/stock/balances`, `/stock/balances/{materialId}` | `stock.balance.read` + `materials.read`, standard scope | Current stock by material |
| GET `/stock/lookup?code=…` | `stock.balance.read` + `materials.read` | Active-material availability by exact code |
| GET `/stock/movements`, `/stock/movements/{id}` | `stock.movements.read`, standard scope | Physical ledger history, including archived sources |
| GET `/stock/postings/{id}` | `stock.movements.read` | Posting header and authorized lines |
| GET `/stock/issues/{movementId}/dispositions` | `stock.movements.read` | Effective return/waste history and remaining disposition capacity |

`MaterialWriteDto` has `code`, `name`, `categoryId`, `baseUnitId`, `quantityPrecision`, `lowStockThreshold` (decimal string or null) and `notes` (string or null). Create defaults absent threshold and notes to null. Update requires both fields and a string `expectedVersion`. Material responses add `id`, `active`, `version`, `openingEstablished`, `unit` (id, symbol, name, maximum precision), `createdAt` and `updatedAt`. Category and unit responses add the same identity, lifecycle, revision and timestamp fields to their metadata. Revisions start at `"0"`. Archive requires a reason and revision, and returns the archived record with its new revision. Hard deletion and reactivation are outside the contract.

`SupplierWriteDto` accepts `{ code, name, contactName?, phone?, email?, notes? }`. Code maps to the single internal `reference`. The limits for these fields are 128, 200, 200, 64, 254 and 1000 characters respectively. The server trims optional values. An absent, null or blank optional value clears that field on replacement. Contact fields are single-line, phone requires a digit when present, and email accepts a single address. The earlier address proposal remains pending company review under IMS-001. Strict supplier writes reject `address`, `reference` and other undocumented fields.

`SupplierDto` returns `id`, `code`, `name`, `active`, string `version`, `createdAt`, `updatedAt` and nullable `contactName`, `phone`, `email` and `notes`. Supplier detail scope requires both `suppliers.read` and `suppliers.update`. Staff holding only the read grant receive null for the four restricted fields on list and detail. Supplier lists use the catalogue bounds and supported search, sort and active filters for both scopes. Use `active=true` for new receipt selection. Mutations require detail scope for their full responses, and replay and operation recovery verify current scope. Recovery returns the supplier UUID as a `supplier` reference. [Supplier catalogue ADR](../adr/017-supplier-catalogue-scope.md)

Catalogue list responses follow the bounded page contract. Defaults are page 1, page size 25, ascending name sort and all lifecycle states for full scope. Full-scope filters include `active=true|false` and materials add `categoryId` and `openingStatus=pending|established`. Use `sort=name|code` and `direction=asc|desc`. Sort ties use UUID after the selected field. Search is literal and case-insensitive. Restricted unit options search name and symbol and sort by name. The server rejects filters outside the caller's scope.

Gate 1 Operational Viewer material rows contain exactly `{ code, name, unit }` for active material lookup. Category/unit lookup returns only active options used by an active material, with `{ code, name }` or `{ symbol, name }`. UUID detail and full list access require standard scope from the current role union. The company Supervisor must receive only its separately reviewed projection.

Writes require a current session, CSRF token and actor-scoped `Idempotency-Key`. Responses use `Cache-Control: no-store`. Create returns 201 with a relative `Location`, and update/archive return 200. Conflicts include `catalogue.duplicateCode` (the field error identifies code, category name or unit symbol), `resource.staleVersion`, `catalogue.archiveBlocked`, `catalogue.historyProtected` and `catalogue.inactive`. Invalid request shape returns 400. Invalid references, threshold range and incompatible precision return 422 with field errors. Quantity strings use up to six supplied decimal places and must also fit the material's precision.

`StockBalanceDto` contains `{ materialId, code, name, categoryName, unit: { symbol, precision }, openingEstablished, active, onHand, reserved, available, lowStockThreshold, lowStockStatus, physicalVersion, version, asOf }`. Quantities and revisions are strings, and a missing threshold is null. `asOf` is the UTC observation time for the returned projection. The page uses one database snapshot for its count and rows. Search matches name or code literally and case-insensitively. Filters are `categoryId`, `active=true|false`, `openingStatus=pending|established` and `lowStock=low|normal|unconfigured|uninitialized`. Use `sort=name|code|available`, `direction=asc|desc`, and the catalogue paging bounds. Sort defaults to name ascending with a UUID tie-breaker.

Pending opening is `uninitialized`. Established stock with no threshold is `unconfigured`. Active established stock at or below its configured threshold is `low`, including an exact zero balance at a zero threshold. Other established stock with a configured threshold is `normal`, including archived materials, which retain `active: false`. Quantities are never aggregated across materials.

`GET /stock/lookup` accepts an encoded `code` and returns `{ code, name, unit, available }`. Available is a decimal string or null for pending opening. Archive or unknown code returns 404. Gate 1 Operational Viewer has lookup, while full list returns 403 and UUID detail returns 404. Company Supervisor job and stock field allowlists remain in API-D04.

Movement pages accept `materialId`, `supplierId`, `jobId` (requires `jobs.read`, returns 403 without it), `type=opening|receipt|issue|in_stock_waste|reusable_return`, inclusive `from` and `to` effective dates in `YYYY-MM-DD`, literal delivery-reference `search` and bounded pagination. `sort=effectiveDate` defaults to descending by effective date, recorded time and posting UUID. Line numbers always ascend within each posting. Supplier filtering and reference search require `suppliers.read`. Other unsupported query parameters return 400.

The [staff issue and return workflows](../../frontend/README.md#issue-return-and-closure-workflows) discover return sources through `type=issue` movement pages with material, date and authorized job filters. Source disposition reads use only `page` and `pageSize`. The movement ID addresses the source issue. A disposition ID identifies a history event, and `returnMovementId` addresses its committed return movement.

`StockMovementDto` includes movement and posting IDs, line number, current material code and name, historical base unit ID and symbol, kind, signed decimal-string delta, physical revision, effective date, recorded UTC time and actor `{ id, displayName }`. Supplier ID, delivery reference, reason and opening links are nullable. For issue movements (IMS-021), optional backwards-compatible fields include `issueSource` (`reserved`, `unreserved_job`, `non_job`), `jobId`, `requirementId`, `jobCardReference` and `consumedReservations` (`[{ eventId, reservationId, quantity, positionVersion }]`). `StockPostingDto` provides the header (including optional nullable `issueReference`, kept separate from `deliveryReference`) and its lines in recorded order. Material, job card reference and actor labels come from current authorized rows. Historic IDs, quantities and document references are preserved through archive. Receipt supplier IDs, references and notes are redacted without `suppliers.read`. Job IDs, requirement IDs, job card references, `consumedReservations` and `issueReference` on any posting containing at least one job-linked line are redacted to `null` without `jobs.read` (pure non-job `issueReference` remains visible). Supplier contact data is excluded in every scope. All-zero opening remains visible through the opening batch API. [Receipt and visibility ADR](../adr/018-stock-receipt-evidence-and-visibility.md) · [Stock issues ADR](../adr/021-source-aware-stock-issues.md)

## 6. Physical stock commands (UC-01, UC-03, UC-04)

Verified receipts (Gate 1), source-aware stock issues (IMS-021) and verified reusable returns (IMS-022) use CSRF, idempotency, bounded exact quantity input and atomic line validation. Ordinary postings require established opening. The waste entries describe planned workflows.

| POST path | Permission | Request / rules |
|---|---|---|
| `/stock/receipts` | `stock.receipt.post` + standard balance and movement scope | `{ supplierId?, deliveryReference, effectiveDate?, notes?, lines: [{ materialId, quantity }] }`. Linked receipts also require `suppliers.read`. |
| `/stock/issues` | `stock.issue.post` + standard balance/movement scope (`+ jobs.read` if any line is job-linked) | `{ effectiveDate?, reference?, notes?, lines: [StockIssueLineRequest] }` (`PostStockIssue`, 1–100 lines, 128 KiB limit). Active job (`reserved`, `unreservedJob`) or authorized non-job purpose (`unreservedNonJob`). Returns `201 Created` `StockIssueResultDto` with `Location: /api/v1/stock/postings/{postingId}`. |
| `/stock/returns` | `stock.return.post` + standard material, balance and movement scope (+ `jobs.read` for job sources) | `{ effectiveDate?, lines: [{ issueMovementId, quantity, reason }] }` with 1–100 ordered lines and a 128 KiB body limit. Returns `201 Created` `StockReturnResultDto`. |
| `/stock/write-off-requests` | Appointed requester with standard stock scope, or independent appointed Director with the decision grants | Bind one material, exact damage evidence and both stock versions. Approval deducts once from current available stock. |
| `/stock/post-issue-waste-requests` and `/contexts/{issueMovementId}` | Family request or decision scope with standard stock and `jobs.read` | Bind one ordinary original issue on an Active job. Approval appends a nonphysical disposition and consumes shared issue capacity. |

Both collections use `GET` for own requests or the scoped review queue, `GET /{id}` for detail, `POST` for creation, and `POST /{id}/approve` and `/reject` for one independent decision. Lists accept `page`, `pageSize`, `scope`, `status`, `materialId`, `requestedFrom` and `requestedTo`. Date filters are inclusive Colombo dates. Approval binds the request revision and reviewer token, and rejects changed submitted evidence. Rejection uses the current request revision and reason even when the supporting evidence has become stale. Results include scoped request, decision and typed effect evidence. Durable replay rechecks current authorization and returns the original committed response. [Approved D1/D2 scope](../adr/029-controlled-write-off-and-post-issue-waste.md)

The IMS-028 proposal details submission, review, decision and authorized results for both workflows. [Proposed API](exception-correction-proposal.md#proposed-http-contracts)

### Verified receipts

Post only physically received, staff-verified items. Supply a single-line delivery reference of up to 128 characters and 1–100 lines in submission order. The JSON body is limited to 128 KiB. Include the active supplier UUID when applicable. If omitted or null, provide a nonblank exception explanation in `notes` of up to 1000 characters. Notes are optional for linked receipts. Each line takes a positive decimal string in the current material’s base unit and must fit its approved precision. Client-supplied actor, unit, stock or ledger metadata is outside the request shape.

The command requires approved opening for every active material and rejects the whole receipt if any line fails. Duplicate material lines preserve their individual quantities and order and increment each affected material’s revisions once. Reserved stays unchanged and available equals on-hand minus reserved. Effective date defaults to the current Colombo date. A supplied date for a new receipt must equal that date. The actual recording time is UTC and server-generated.

The response is 201 `OperationResultDto` with `Location` pointing to the committed posting. Reservation, disposition and job arrays are empty. Receipt and recovery references use `stock_posting` and `stock_movement`. Replay returns the original committed quantities and timestamps with `Idempotency-Replayed: true`. To display current balances, refetch after a confirmed commit. A 404 from operation status leaves the result unresolved and the client should retain its original key and payload.

Malformed bodies and keys return 400. Semantic validation errors return 422, with `lines[i].quantity` for disallowed precision or sign and `notes` for missing exception evidence. Unknown material or supplier returns 404. Archived materials or suppliers and missing opening evidence return 409. A different payload or action with the same actor and key returns `operation.keyConflict`. [Receipt and visibility ADR](../adr/018-stock-receipt-evidence-and-visibility.md)

Planned Q-08 guard. A lawful same-key replay returns original serialized result subject to current authorization. For a new key, check normalized delivery evidence under the supplier lock using the reviewed warn/block policy. Return a scoped field-level warning or conflict suitable for the form. If approved, an acknowledgment or exception needs durable reason and exact evidence, including recheck under concurrency. Preserve display references, consider prior/archived data and define supplier-less comparison separately before migration.

Planned Q-12 late path. Keep `effectiveDate` separate from occurrence evidence, recorded UTC, approval and commit instants. An elapsed 48-hour policy needs an attributable occurrence timestamp and timezone. Calendar dates use Asia/Colombo. Decide types, roles, reason, max age and period handling. Pending older entries need a bounded approval representation if chosen. Enforce current stock, permission and opening at posting. Keep request fingerprint versions compatible so previous authorized replay keeps original timestamps and data without rerunning new policy checks.

### Implemented source-aware stock issues (IMS-021)

`POST /api/v1/stock/issues` (`operationId: PostStockIssue`, `201 Created` with `Location: /api/v1/stock/postings/{postingId}`, strict `additionalProperties: false`, 1–100 lines, 128 KiB limit) accepts `{ effectiveDate?, reference?, notes?, lines }` where each line selects one mutually exclusive `kind`:

- `{ kind: "reserved", jobId, expectedJobVersion, expectedApprovedRevision, requirementId, materialId, quantity, allocations: [{ reservationId, quantity, expectedReservationVersion }], expectedStockVersion? }`: `allocations` must contain distinct reservation UUIDs summing exactly to `quantity`, all belonging to the same active job, approved requirement and material, each `<= remaining`. Cross-line consumption of the same reservation is aggregated so `reservation.version` advances once per operation while emitting one immutable `consumed` event per `(issue_movement_id, reservation_id)`. Disallows `purpose`.
- `{ kind: "unreservedJob", jobId, expectedJobVersion, expectedApprovedRevision, requirementId, materialId, quantity, expectedStockVersion? }`: consumes free available stock (`A`) and approved unallocated demand `U = max(0, Q - I - S)` where `I` is real authoritative `effectiveNetIssued`. Disallows `allocations` and `purpose`.
- `{ kind: "unreservedNonJob", materialId, quantity, purpose, expectedStockVersion? }`: consumes free available stock (`A`) for a meaningful internal purpose (trimmed, up to 1000 chars, at least one letter or digit). Disallows `jobId`, `requirementId`, `allocations` and job/revision version tokens. Works for authorized issuers without `jobs.read`.

Explicit `reserved` and `unreservedJob` lines may appear in the same request; `IStockWriter.StageIssue` commits all movements and `consumed` events atomically, advancing each affected material's `physical_version` and `version` once per operation in canonical `StockLockPlan` order (jobs then materials). Foreign job requirements/reservations are rejected without locking unrelated jobs. Effective date defaults to the current `Asia/Colombo` date (`422 date.invalid` when an explicit date differs on a new key). Replay and `GET /operations/{id}` recovery recheck live `jobs.read` whenever the committed receipt contains job references (`403 auth.forbidden` on replay, `404 resource.notFound` on recovery if revoked). [Stock issues ADR](../adr/021-source-aware-stock-issues.md)

Example reserved issue (IDs illustrative valid UUIDs):

```http
POST /api/v1/stock/issues
Content-Type: application/json
Idempotency-Key: 5f94a470-3983-4a96-a900-2a658cf84bb7
X-CSRF-Token: <request token>
```

```json
{
  "reference": "ISS-SYN-001",
  "lines": [{
    "kind": "reserved",
    "jobId": "10000000-0000-4000-8000-000000000000",
    "expectedJobVersion": "1",
    "expectedApprovedRevision": "2",
    "requirementId": "10000000-0000-4000-8000-000000000001",
    "materialId": "10000000-0000-4000-8000-000000000003",
    "quantity": "2",
    "allocations": [{"reservationId":"10000000-0000-4000-8000-000000000002","quantity":"2","expectedReservationVersion":"0"}]
  }]
}
```

Given H=10/R=3/A=7 and a valid reservation of 3, issuing 2 commits H=8/R=1/A=7. The response is `201 Created` `StockIssueResultDto` with `Location: /api/v1/stock/postings/{postingId}`, ordered `lines`, `consumedReservations`, `balances` and `resultReferences`. An identical replay returns the original committed result after later changes or Colombo midnight. Refetch live balances separately.

### Verified reusable returns

`PostStockReturn` derives material, historical base unit, and any job requirement from the original issue movement. Submit a positive exact quantity in that unit and a meaningful reason of at most 1000 characters. A supplied `effectiveDate` for a new return must match the current Colombo business date. Repeated source IDs share capacity and keep their submission order. Returning 1 from the example issue above commits H=9/R=1/A=8 and reduces effective net issued from 2 to 1.

The `201 Created` response contains `operationId`, `committedAt`, `recordedAt`, `effectiveDate`, `postingId`, ordered movement and disposition IDs and line details, affected balances and jobs, and scoped `resultReferences`. The `Location` points to the return posting. Each line reports the cumulative returned quantity and remaining disposition capacity after that line. Same-key replay preserves this snapshot. `GET /api/v1/operations/{clientOperationId}` recovers references for the original authorized actor. A 404 leaves the outcome unresolved.

`GET /api/v1/stock/issues/{movementId}/dispositions` (`GetIssueDispositions`) requires `stock.movements.read` and `jobs.read` for job sources. It provides original issue, unit and job evidence, effective returns, effective waste and remaining capacity. The paged history includes movement and reason for a reusable return. A waste row has a null return movement and private reason. Use `page` and `pageSize` (default 25, maximum 100, maximum offset 100,000). Totals and ordered history use one committed snapshot.

Unknown, inaccessible and wrong-kind issues return 404. Precision and date validation return 422. Excess capacity returns `409 stock.dispositionCapacity`. An archived or incompatible source returns `409 stock.returnSourceIneligible`. Return movements appear as `type=reusable_return` in history. Authorized readers receive the source as `originalMovementId` and its `dispositionId`. When job scope is absent the job-linked line still shows the physical quantity and redacts the original and disposition IDs and reason. [Reusable returns ADR](../adr/023-reusable-returns-and-issue-dispositions.md)

## 7. Jobs and allocation (UC-02, UC-10, UC-11)

### Implemented draft and scoped reads

| Method and path | Authorization | Contract |
|---|---|---|
| GET `/jobs` | `jobs.read` | Paged job summaries with requirement count. Filter by exact lifecycle and literal reference/title search. Sort by `updatedAt` (default descending) or `jobCardReference` (default ascending), then UUID. |
| GET `/jobs/{id}` | `jobs.read` | `{ job, requirementRevision }` with the current bounded snapshot. |
| GET `/jobs/{id}/requirement-revisions/{revision}` | `jobs.read` | One immutable snapshot by positive job-scoped revision string. Missing job or revision returns 404. |
| POST `/jobs` | `jobs.create` and `jobs.read` | `{ jobCardReference, title, requirements: [{materialId, requiredQuantity}] }`. A 201 returns the committed draft detail and its relative Location. |
| PUT `/jobs/{id}/requirements/{materialId}` | `jobs.update` and `jobs.read` | `{ requiredQuantity, expectedJobVersion, expectedRequirementVersion, reason }`. A 200 returns the newly committed detail. Use explicit null for an absent material and the current line version to edit an existing one. |

Writes use antiforgery, actor-scoped idempotency and a 128 KiB limit. The initial snapshot supports 0–100 distinct materials. An edit preserves identities and supports up to 100 current lines. Use exact positive decimal strings, string revisions, a trimmed 128-character external reference and a short title of up to 200 characters. The server derives the base unit and validates submitted precision before canonicalization and again under lock. Duplicate material lines fail. Creation treats the valid requirement array as an unordered set for replay. Archive, stale revisions, duplicate normalized references and unsupported non-Draft edits return scoped Problem Details. Draft line removal and job identity rename have no draft command; approval and activation use `POST /jobs/{id}/activate` below.

Draft detail distinguishes pending opening and inactive material. Each revision returns exact historical quantity and unit, attribution, reason and approval fields. Material labels and opening/active flags are current lookup context. Draft approval references are null. The stored committed response replays independently of current job reads. Operation recovery returns the job UUID and affected stable requirement UUIDs after current write and read checks. Existing Management/Factory Manager grants write, and Staff Viewer standard scope reads. Company Supervisor access requires a later restricted contract. See [ADR-019](../adr/019-job-draft-revisions.md).

### Implemented reservation preview, activation, reads, allocation, release and reallocation (IMS-020 / ADR-022)

| Method and path | Authorization | Contract |
|---|---|---|
| GET `/jobs/{id}/allocation-plan` | `jobs.read` + `stock.balance.read` + `materials.read` (standard balance scope) | Read-only initial allocation and shortage preview (`PreviewJobAllocationPlan`) for a Draft job inside a `REPEATABLE READ` snapshot. Reports `activationEnabled: true`, `actorCanActivate`, `planEligible`, `canActivate` (`activationEnabled && actorCanActivate && planEligible`), `emptyBom`, and per-line `availableQuantity` (`null` if pending opening), `proposedAllocation` (`min(required, available)`), `proposedShortage`, `stockVersion`, `stockPhysicalVersion`, `eligible` and `ineligibilityReason` (`material_inactive` or `opening_required`). Returns 409 `job.draftRequired` for non-Draft jobs. |
| POST `/jobs/{id}/activate` | `jobs.activate` + `jobs.reserve` + `jobs.read` | `{ expectedJobVersion, expectedRequirementRevision, reason, allocations: [{ requirementId, materialId, requiredQuantity, proposedAllocation, expectedStockVersion }], signOffReference? }` (`ActivateJob`, 128 KiB limit). Authenticated digital BOM sign-off (`Q04-D2`/`Q04-D3`; self-prepared approval allowed; optional `signOffReference`, `null` when omitted), exact automatic maximum initial allocation (`Q05-D2`, rejecting deliberate under-allocation with `409 job.staleAllocationPlan` and stale `expectedStockVersion` even on net-zero reallocation or receipt increase), omits reservations/events/version bumps for verified zero-allocation lines (`Q05-D3`), transitions `draft -> active` atomically under `ims_runtime`. Returns `200 OK` `ActivateJobResultDto` (without warehouse `onHand`/`lowStockThreshold`). |
| GET `/jobs/{id}/reservations` | `jobs.read` | Approved requirement commitment summaries (`requirements`, empty for Draft with `hasApprovedRequirements: false`, exposing `approvedQuantity`, real `effectiveNetIssued`, `allocatedTotal`, `releasedTotal`, `consumedTotal`, `outstandingReserved`, `unallocatedDemand`, `shortage`) and bounded reservation history (`reservations` page, exposing `consumedQuantity`, `pageSize` 1–100, filters `requirementId`, `materialId`, `onlyOutstanding=true|false`, `sort=createdAt`, `direction=asc|desc`, default descending). `currentAvailable` is a separate free-stock indicator populated only when the caller holds standard stock balance scope (`currentAvailableDisclosed: true`); otherwise `null` with `currentAvailableDisclosed: false`. |
| GET `/jobs/{id}/reservations/{reservationId}/events` | `jobs.read` | Bounded page (`ListJobReservationEvents`, default ascending `recordedAt, eventNo, id`) of immutable `allocated`, `released` and `consumed` events (with nullable `issueMovementId`) for a reservation owned by `{id}`. Returns 404 when missing or owned by another job. |
| POST `/jobs/{id}/reservations` | `jobs.reserve` + `jobs.read` | `{ expectedJobVersion, expectedApprovedRevision, reason?, lines: [{ requirementId, materialId, quantity, expectedStockVersion? }] }` (`ReserveJobStock`, 1–100 distinct requirements, 128 KiB limit). Exact all-or-none active-job allocation; checks capacity against real `effectiveNetIssued`; never silently clamps below requested quantity. Returns 201 `JobReservationOperationDto` with `Location: /api/v1/jobs/{id}/reservations`. |
| POST `/jobs/{id}/reservations/release` | `jobs.release` + `jobs.read` | `{ expectedJobVersion, reason, lines: [{ reservationId, requirementId, materialId, quantity, expectedReservationVersion }] }` (`ReleaseJobReservation`, 1–100 distinct reservations, required reason). Partial or complete release; retains zero-remaining reservations as immutable history. Returns 200 `JobReservationOperationDto`. |
| POST `/jobs/reservations/reallocate` | `jobs.release` + `jobs.reserve` + `jobs.read` | `{ sourceJobId, expectedSourceJobVersion, destinationJobId, expectedDestinationJobVersion, expectedDestinationApprovedRevision, reason, lines: [{ sourceReservationId, sourceRequirementId, destinationRequirementId, materialId, quantity, expectedSourceReservationVersion }] }` (`ReallocateJobStock`, two distinct active jobs, matching material per line, required reason). Locks both jobs in ascending UUID order, checks destination demand against real `effectiveNetIssued`, preserves total `H` and `R`, and advances `stock_positions.version` once per affected material without advancing `physicalVersion`. Returns 200 `JobReallocationOperationDto`. |

Separate release followed by a separate reserve returns released stock to general availability between requests and is **not** an atomic transfer. Use `ReallocateJobStock` when an atomic cross-job move is required. Reservation and activation mutation DTOs intentionally omit full stock balances so their minimal grants remain enforceable without expanding to `stock.balance.read` or `stock.movements.read`. Exact decimal scale is validated against material precision before canonical fingerprint hashing and again under lock. Replay returns the original committed snapshot (never recomputed live remaining quantities) after revalidating all required action permissions and `jobs.read`. Operation recovery (`GET /operations/{clientOperationId}`) returns safe `job`, `job_requirement`, `reservation` and `reservation_event` references.

`JobRequirementRevisionDto` on `GET /jobs/{id}` and `GET /jobs/{id}/requirement-revisions/{revision}` includes optional nullable `signOffReference` (`null` for drafts and for approved snapshots committed without an external reference). Key conflict/validation codes: `job.invalidState`, `job.draftRequired`, `job.emptyBom`, `job.staleAllocationPlan`, `job.duplicateRequirement`, `stock.duplicateReservation`, `job.requirementConflict`, `stock.reservationConflict`, `stock.insufficientAvailable`, `stock.openingRequired`, `job.materialInactive`, `resource.staleVersion`, `quantity.invalid`, `quantity.precision`. See [ADR-020](../adr/020-stock-reservations-and-activation-gate.md) and [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md).

### Job readiness and ordinary closure

| Method and path | Required permissions | Behavior |
|---|---|---|
| GET `/jobs/{id}/readiness` | `jobs.read` | One authorized snapshot of approved quantities, gross issues, reusable returns, net issues, current commitments, closure eligibility, and stored closure evidence. Standard stock scope adds live free stock and stock revisions. |
| POST `/jobs/{id}/complete` | `jobs.close` and `jobs.read` | Complete an Active job with current reviewed state, reconciled materials and required digital confirmation. Return 200 with the committed closure evidence and release references. |
| POST `/jobs/{id}/cancel` | `jobs.close` and `jobs.read` | Cancel a Draft or an Active job with zero effective net issued. Supply a current review and cancellation reason. Release all outstanding reservations atomically. |
| Job exception request and decision (IMS-028/030) | Scoped requester and reviewed approving authority | Immutable exact proposed change with reasons, target job/material/revision, bounded quantity/decision, and distinct approver where required. See Q-06d. |

The generated contract includes draft jobs, reservations, activation, source-aware issues, reusable returns, and IMS-023 readiness and ordinary closure. The generated contract also includes read-only staff administration and IMS-027 stock reconciliation. Active BOM changes and exceptional workflows await their reviewed contracts.

`GetJobReadiness` returns job and revision IDs, an opaque `reviewToken` for Draft or Active, current eligibility and blocker codes, `requirements`, and nullable immutable `closure` evidence. Draft has no approved commitment rows. Each approved line distinguishes original and current approved quantity, gross issued, reusable returned, effective net issued, outstanding reserved, unallocated demand, and remaining issue demand. The row has a historical unit and precision. Quantities are decimal strings and revisions are strings. Gross and returned lifetime totals can exceed one stock position's range.

Coverage is `covered`, `partiallyCovered`, or `unallocated`. `fullyNetIssued` is separate from coverage and from eligibility to close. `effectivePostIssueWaste` records waste independently of net issued. `nonWasteNetIssued` subtracts waste for context. Unresolved waste produces `job.wasteSettlementRequired` for ordinary completion and cancellation. `currentAvailable`, `currentlyCoverableShortage` and stock revisions are null without standard availability scope. The same database snapshot supplies availability and job values. Active jobs support the reviewed waste API. Replacement and exceptional settlement are separately gated.

Both closure requests require `expectedJobVersion`, `reviewToken` and a meaningful `reason`. Send `expectedApprovedRevision` for an Active job. A Draft cancellation sends null or omits that field. Completion requires `installationConfirmed`, `customerHandoverConfirmed` and `materialReconciliationConfirmed` set to true, plus `supervisorConfirmation`. `externalHandoverReference` is optional. These attestations accompany the authenticated actor’s digital confirmation.

Closure uses named staff authentication, CSRF and a UUID `Idempotency-Key`. The action includes automatic release under Q05-D6. Results return `operationId`, `committedAt`, `closure`, `releasedReservations` and scoped `resultReferences`. The evidence records the exact prior and resulting versions, UTC recording time and Colombo date. Same-key replay returns the committed snapshot. An operation status 404 leaves an uncertain outcome unresolved.

`409 job.staleClosureReview` requires a new review after job, approval, issue, return or reservation changes. Unrelated stock changes preserve a reviewed token. `job.invalidClosureState` covers disallowed transitions. `job.closureReconciliation` covers outstanding issued material for cancellation and unfulfilled or inconsistent approved demand for completion. For the latter, the supported ordinary case has net issued equal to approved quantity, with reconciled handover and zero remaining reservations. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

### Planned approved revisions and exceptions

Active BOM changes require an attributable approved revision that preserves the original approval. IMS-030 applies the IMS-028 contract to job decisions.

IMS-030 accepts a Factory Manager's endorsed reduction through `POST /api/v1/jobs/{id}/requirement-reduction-requests`. Send an idempotency key, the requirement ID, current job, approved revision and requirement versions, and the current job-readiness review token. Include a positive `proposedApprovedQuantity` decimal string, `confirmScopeRevision: true`, a revised drawing or scope reference and a reason. The server locks the job, compares the reviewed commitments and requires a strict reduction that covers effective net issues. Recorded waste and executed overrun block a reduction.

If unused reservations must be released, supply `releasePlan` with each `reservationId`, exact `quantity` and `expectedReservationVersion`. The sum must equal `max(0, effectiveNetIssued + outstandingReserved - proposedApprovedQuantity)`. Releases belong to this requirement and require `jobs.release`. Insufficient, excessive, stale or unrelated releases cannot be approved. Omit the plan when the proposal already covers all outstanding commitments.

Submission returns `201 Created` with a pending request and a Location header. The requester and appointed Directors can read the frozen evidence and any decision at `GET /api/v1/jobs/{id}/requirement-reduction-requests/{requestId}`. A current pending request exposes an actor-bound `reviewToken` to an independent Director. A stale basis exposes `approvalBlocker: "control.staleReview"` to that reviewer.

The appointed Director posts a reason and the token to `/{requestId}/approve`, or posts a reason to `/{requestId}/reject`, under the same request collection. Both carry an idempotency key. Approval rechecks the complete reviewed job basis under the job lock. The approved snapshot copies the previous revision, changes only the reviewed quantity and its requirement version, and preserves the original approved revision. The decision, job revision, any reviewed reservation releases, audit and receipt commit together. A stale request can be independently rejected. Rejection records the decision without changing the BOM or reservations.

### Implemented job decisions

Use the typed collections under `/api/v1/jobs/{id}/` in [OpenAPI](openapi.json). Each uses POST on the collection, GET on `/{requestId}` and POST on `/{requestId}/approve` or `/{requestId}/reject`. Keep a distinct operation key per command. The request freezes the proposal. Approval rechecks the evidence and executes only the reviewed effect. A requester's own approval cannot authorize it. The generic collection in the [design proposal](exception-correction-proposal.md#common-request-and-decisions) is not a live route.

| Collection | Evidence and approved effect |
| --- | --- |
| `requirement-reduction-requests` | Current readiness, versioned requirement and exact release plan as above. Creates a revision and preserves the first approved BOM. |
| `waste-replacement-requests` | GET `/sources/{wasteId}` supplies the unused source budget. Approval issues one exact replacement. |
| `overrun-requests` | GET `/requirements/{requirementId}` provides eligibility, effective and executed overrun, stock availability and basis token. Approval issues the agreed additional quantity, separately from ordinary usage. |
| `exceptional-closure-requests` | GET `/basis` supplies the versioned material and reservation evidence. Approval closes against the reviewed settlement and releases unused reservations. |

Exceptional closure variants are `completeWithSettlement`, `completeUnderConsumption` and `cancelWithIssuedMaterial`. Reconcile each line so accounted quantity plus waste equals issued quantity. Exact completion must meet its installation target. Under-consumption needs a reason for each shortfall. Cancellation with retained issued material needs a retention reason for each positive accounted quantity. Completion requires handover evidence. Subsequent reusable returns update current history without rewriting the closure snapshot.

### Waste replacement requests (IMS-030)

Use `GET /api/v1/jobs/{id}/waste-replacement-requests/sources/{wasteId}` for the approved post-issue waste disposition. The basis supplies exact unused waste, free stock and remaining usable demand for the same active job and requirement. Submit `{ wasteId, quantity, expectedBasisToken, reason }` to the request collection. Submission requires `jobs.exception.request`, job visibility, and standard stock scope.

The requester and appointed Directors can open individual requests. A distinct Director with `jobs.exception.approve`, `controls.director.decide`, job visibility, and standard stock scope can approve with the actor-bound review token and reason, or reject with a reason. Mutations require idempotency keys. Approval revalidates the basis and commits one job-linked, unreserved issue together with the decision and audit. The original BOM, approved waste and reservations are preserved.

Job readiness measures ordinary demand separately from effective waste replacements. Returning a replacement restores stock and reduces its effective quantity. It does not replenish the source waste budget. Existing movement history includes the approved replacement issue and applicable returns. Ordinary completion still requires waste settlement.

## 8. Counts, adjustment and correction (UC-05, UC-13)

IMS-027 implements the count and adjustment routes below. The separate IMS-028 proposal describes the scoped correction API.

| Method and path | Permission | Request / response |
|---|---|---|
| GET `/stock/counts`, `/stock/counts/{id}` | `counts.read` | Count history and derived difference |
| POST `/stock/counts` | `counts.record` + `counts.read` | `{ materialId, observedQuantity, expectedPhysicalVersion, notes? }`; count observation only |
| GET `/stock/adjustments`, `/stock/adjustments/{id}` | `adjustments.read` | Filter pending/posted/rejected, material/date |
| POST `/stock/adjustments` | `adjustments.request` + `adjustments.read` | `{ countId, reason }`; derive signed difference from count |
| POST `/stock/adjustments/{id}/approve` | `adjustments.approve` + `adjustments.read` | `{ expectedVersion, reason }`; independent review + physical posting |
| POST `/stock/adjustments/{id}/reject` | `adjustments.approve` + `adjustments.read` | `{ expectedVersion, reason }`; terminal decision, no stock effect |

The operator obtains the physical version from the balance before the observation, coordinates the observation with stockroom activity, then submits the observed quantity and version for one active material with verified opening. The server captures expected on-hand, base unit, precision, actor and submission times under the position lock. Zero observations and evidence below reserved stock are valid. The response includes `difference` (observed minus expected) and `physicalVersionAtCount`. The count and adjustment list routes support material and inclusive Colombo date filters, bounded pagination and recorded/requested time ordering. Adjustment lists also support `status`.

Count recording and request creation return `201` with a detail `Location`. Decisions return `200`. Writes require CSRF and an idempotency key. The server derives the adjustment delta from count evidence and allows one pending or posted request per count with a nonzero discrepancy. Approval requires a distinct actor and rechecks the request version, count physical version and current reserved quantity under the position lock. A physical change, including moves with offsetting quantities, requires a fresh observation. A reservation-only change can block approval until authorized allocation resolution. Rejection records the decision and leaves the ledger untouched. Requests and decisions require a reason. [Stock reconciliation ADR](../adr/026-stock-counts-and-independent-adjustments.md)

The adjustment response includes count evidence, status, version, requester, decision actor and reasons, and the posting ID when posted. Use standard operation recovery for committed references.

The `/stock/corrections` queue and decision routes currently support [single-line receipt overstatement](../adr/031-receipt-overstatement-correction.md) only. The server derives the compensating effect and checks the source, current capacity and dependencies at approval. Other targets and reservation treatments remain in the [IMS-028 proposal](exception-correction-proposal.md#proposed-http-contracts).

## 9. Opening stock and optional imports (UC-12)

| Method and path | Permission | Request / response |
|---|---|---|
| GET `/opening/batches`, `/opening/batches/{id}` | `opening.prepare` OR `opening.approve` | Drafts, pending and historical batches |
| POST `/opening/batches` | `opening.prepare` | `{ baselineDate, sourceReference, lines: [{ materialId, baseUnitId, quantity, sourceRowReference? }] }`; manual entry, draft only |
| PUT `/opening/batches/{id}` | `opening.prepare` | Same fields + expectedVersion; draft-only replacement |
| POST `/opening/batches/{id}/submit` | `opening.prepare` | `{ expectedVersion }`; validated draft, pending review |
| POST `/opening/batches/{id}/approve` | `opening.approve` | `{ expectedVersion, reason, signOffReference }`; distinct reviewer; commit baseline atomically |
| POST `/opening/batches/{id}/reject` | `opening.approve` | `{ expectedVersion, reason }`, distinct reviewer and no stock effect |
| POST `/imports/opening/preview` | `opening.prepare` | Optional FR-IMP-02; multipart CSV, bounded row/byte counts; validated rows and errors, no posting |
| POST `/imports/catalogue/preview` | `materials.create` | Optional FR-IMP-02; bounded CSV; validated proposed creates/errors |
| POST `/imports/catalogue/commit` | `materials.create` | Optional FR-IMP-02; exact validated row array, revalidate atomically; new materials only |

Opening DTO includes id, baselineDate, sourceReference, status `draft|pending|posted|rejected`, preparedBy/At, decision metadata, version and lines. Require valid unit and unique material per batch; zero quantity allowed, negative invalid; one approved establishment per material. Even all-zero batch writes establishment records, operation receipt and audit but no physical posting. Existing initialized material never reopens via import. Use controlled sign-off and approved evidence reference; no historical reconstruction. Approve validates every line and current initialization under lock, then all changes commit or none. Draft preparer identity must remain the actual accountable preparer: restrict editing/submission to creator or explicitly transfer with audited new preparer (MVP creator only). Record signOffReference in approved audit evidence with source reference; no unapproved real files stored in repo. Manual entry is required; optional CSV preview returns `{ rows, errors: [{ row, field, code, message }], valid }`, no persistent upload needed; valid opening rows sent into draft API and revalidated. Reject dangerous formulas, avoid evaluating spreadsheet content, cap sizes; optional XLSX support deferred. Optional import commits are idempotent; no partial create or silent merge.

IMS-015 lists batch summaries, with `status` filtering and preparation time and UUID in descending order by default. Detail includes the ordered lines and nullable `openingMovementId` on each line. Creation returns 201 with Location. Replacement and submission return the batch at its new version. Decisions return `{ batch, result }`, where a rejection uses null and approval returns the operation result with `effectiveDate`. All-zero approval returns null `postingId`, empty `movementIds` and initialized balance snapshots. The observation date remains `baselineDate`. Staff identities and timestamps are server-assigned. Manual entry accepts up to 100 lines and 128 KiB per request. Use signed count-sheet references and deliberately split large company categories. Approval by a distinct Director posts all lines or none.

Opening writes use standard CSRF, idempotency and no-store rules. The creator controls draft changes and submission. Posted and rejected batches are terminal. A self-decision yields 403 `approval.selfApproval`, an already established material yields 409 `opening.alreadyEstablished`, and an invalid transition yields 409 `opening.invalidState`. Recovery uses the original operation key and returns authorized references without revealing audit snapshots. [Manual opening ADR](../adr/016-manual-opening-establishment.md)

## 10. Reports, audit and operational endpoints

IMS-034 implements the current and date-range report routes below. Each requires the existing report permission, a current Management or Factory Manager role, and the source permissions declared in OpenAPI. Supplier and job movement evidence keeps its existing field and filter restrictions. The audit reads (IMS-036, [ADR 025](../adr/025-audit-read-api.md)) retain separate scopes.

| Method and path | Permission | Scope |
|---|---|---|
| GET `/dashboard` | `reports.read` | Active/initialized item counts, low-stock counts, scoped recent movements and actionable job shortages; bounded lists |
| GET `/reports/stock-balances` | `reports.read` | Current H/R/A, units, opening state and low-stock filter. Historical cutoff only under reviewed Q-09/Q-12 policy. |
| GET `/reports/movements` | `reports.read` | Separate receipt and issue range views with date/material basis and authorized evidence. |
| GET `/reports/job-usage` | `reports.read` + `jobs.read` | One row per approved job/material requirement. Original and current approvals, ordinary gross issues, reusable returns and net issues, approved post-issue waste (already included in net issued), outstanding reservation and active shortage. Separate exact decimal strings `replacementIssued`, `replacementReturned`, `overrunIssued`, `overrunReturned` count executed decisions and their linked returns. Exact job/material filters and `shortagesOnly`. |
| GET `/reports/returns-waste` | `reports.read` + `stock.movements.read` + `jobs.read` | Q-09a returns and wastage area. One row per committed reusable return, approved in-stock write-off and approved post-issue waste, with `stockEffect` (`increase`, `decrease`, `none`), job and source issue links. Inclusive Colombo `from`/`to`, `materialId`, `type`, paging by effective date. `materialTotals` cover the whole filtered set per material and base unit and never combine units. Pending or rejected requests and private evidence are excluded. Date-range events only, not a historical balance. Waste replacements remain visible as issues in the movement report. |
| GET `/reports/discrepancies`, `/reports/discrepancies/counts` | `reports.read` + source read grants | Count observations and count-linked adjustment requests and decisions. Colombo date filters use request or count recording dates respectively. |
| GET `/reports/material-trends` | `reports.read` | Optional FR-RPT-03; material/unit grouped receipts/usage |
| GET `/reports/{report}/export` | `reports.export` + the permissions of that report | Proposed first Q-09c increment (ADR 032). Same filters, sorting and scope checks as the JSON report; `page`/`pageSize` ignored. Excel-compatible UTF-8 CSV with byte-order mark; text cells that could run as formulas get a leading apostrophe. More than 10,000 rows returns 422 `report.exportTooLarge`, never a truncated file. Each export records a security-scope `report.exported` audit event with filters and row count before the file is returned. Confirm CSV/PDF, printed issue slips and job summary priorities under Q-09c. |
| GET `/audit/business` | `audit.business.read` (Management only, interim Q-03f) | `ListBusinessAuditEvents`: paged business events, newest first; exact `actorId`, `action`, `targetType`, `targetId`; UTC `from` (inclusive) and `to` (exclusive). Actor `{id, displayName}`, redacted `before`/`after` JSON, typed `relatedReferences`, `redactions`. |
| GET `/audit/security` | `audit.security.read` (System Admin only) | `ListSecurityAuditEvents`: same paging and filters. Actor adds `username`; `before`/`after` limited to `{isActive, roleCodes}` plus `approvalReference`; every other value withheld and listed in `redactions`. |
| GET `/health/live` | Deployment health route outside API prefix (minimal public or internal) | Process health only |
| GET `/health/ready` | Internal infrastructure access | DB/schema readiness; no secrets, sanitized status |

Return typed rows with current or historical basis, applied filters, timezone and effective/recorded cutoff or approved snapshot policy. Reconstruct historical H and R from matching event scopes. Show historical H only when R cannot be reconstructed. Mark unestablished materials at cutoff. Do not sum unlike units. Authorized CSV neutralizes formula-triggering text and uses no-store. Any PDF/print projection retains scope and filter context. Separate typed redacted business and security audit; no credentials or record mutation. Audit reads reject `search` and unknown or repeated parameters, and have no mutation route; neither audit permission implies the other.

The balance report returns `basis: "current"` and a UTC query timestamp. Pending opening has null quantities. Initialized zero and unconfigured thresholds remain distinct. Unit totals group the complete filtered set by stable base-unit ID in the same database snapshot as the page. Totals exclude pending opening. Aggregates are exact decimal strings and can exceed the magnitude limit for a single posted quantity. No cross-unit total is provided.

Movement filters `from` and `to` refer to inclusive Colombo effective dates. A range selects committed events and does not represent a balance at its end. The balance report rejects historical cutoff parameters. A historical balance needs the reviewed effective and recorded cutoff policy for opening evidence, physical movements and reservation events (Q-09/Q-12). Current reservations are never substituted into historical results.

Job shortage is the unallocated portion of current approved demand after net issues and outstanding reservations on active jobs. The dashboard includes up to ten low-stock items, recent movements and shortage rows per preview. Its sections use current reads and can reflect different committed snapshots during concurrent posting. Standard list paging applies to report details. Export and the dashboard UI are separate follow-up work.

## 11. Error contract

Use Problem Details with stable `code`, `traceId` and optional `errors` array. Never expose inaccessible identifiers, stack traces or internal SQL. Use `instance` only if safe. Frontend must branch on machine code, not English text. Distinguish invalid input from current-state conflict.

```json
{
  "type": "about:blank",
  "title": "Insufficient available stock",
  "status": 409,
  "detail": "Review the current balance and revise the requested quantity.",
  "code": "stock.insufficientAvailable",
  "traceId": "example-trace",
  "errors": [{ "path": "lines[0].quantity", "code": "stock.insufficientAvailable", "message": "Requested quantity exceeds available stock." }]
}
```

| HTTP | Codes (proposed stable keys) | Client action |
|---|---|---|
| 400 | `request.invalid`, `csrf.invalid`, `auth.httpsRequired`, `operation.keyRequired`, `operation.invalidKey` | Correct the request, refresh CSRF if needed, and use HTTPS for production credentials. |
| 401 | `auth.required`, `auth.invalidCredentials` | Sign in; preserve safe draft; resolve unknown outcome |
| 403 | `auth.forbidden`, `auth.passwordChangeRequired`, `approval.selfApproval`, `users.privilegeChangeDenied` | Deny; no mutation; show appropriate guidance |
| 404 | `resource.notFound` | Missing or not visible; refresh list; operation lookup absence not definitive |
| 409 | `operation.keyConflict`, `resource.staleVersion`, `stock.insufficientAvailable`, `stock.openingRequired`, `stock.reservationConflict`, `stock.dispositionExceeded`, `job.invalidState`, `job.requirementConflict`, `count.stale`, `adjustment.noDiscrepancy`, `adjustment.requestExists`, `adjustment.reservedConflict`, `approval.alreadyDecided`, `opening.alreadyEstablished`, `correction.dependencyConflict`, `catalogue.duplicateCode`, `catalogue.archiveBlocked` | Refresh permitted state; resolve business conflict; new key only for new/revised action |
| 413 / 415 | `request.tooLarge`, `request.unsupportedMediaType` | Reduce payload or change format |
| 422 | `quantity.invalid`, `quantity.precision`, `unit.mismatch`, `date.invalid`, `validation.failed`, `correction.unsupportedPlan` | Show per-field/line errors; no partial posting |
| 429 | `auth.rateLimited`, `rateLimit.exceeded` | Observe `Retry-After` when present. Preserve operation keys for business mutations. |
| 500 / 503 | `server.unexpected`, `server.unavailable` | Safe error; outcome may be uncertain; recover same key, bounded retries |

Validation error paths use JSON property names and zero-based line indices; no echo of secret fields. Return safe current quantities/version on conflicts only when caller has read scope; otherwise instruct refresh by permitted workflow. For non-existent resource use 404 when safe; malformed UUID is 400. Distinct approval failure remains 403 even with multiple roles; terminal state and stale evidence are 409. Add correlation ID to response and sanitized structured logs. Rate-limited authentication should remain generic.

## 12. Frontend integration and API implementation

Backend structure (proposal):

```text
backend/src/Inventory.Api/
  Endpoints/
    Auth/ Users/ Catalogue/ Suppliers/ Stock/ Jobs/
    Reconciliation/ Opening/ Reports/ Audit/ Operations/
  Contracts/
  Authorization/
  Errors/
  OpenApi/
  Program.cs
frontend/src/
  lib/api/
    generated/         # generated from reviewed OpenAPI; do not hand-edit
    client.ts          # same-origin fetch, CSRF, error parsing
    operation-keys.ts  # mutation identity and recovery
  features/
    auth/ dashboard/ materials/ suppliers/ stock-movements/
    jobs/ reconciliation/ reporting/ users/ opening/ audit/
```

Use explicit endpoint-to-handler mapping and stable OpenAPI operation IDs. The API metadata defines schema types, required fields, cookie security, CSRF headers, permission groups and Problem Details. The generated types and Zod validators feed the shared fetch client. Codes under the future inventory and operation-receipt contracts remain reserved until their workflows implement them. [Contract workflow](../../backend/README.md#maintain-the-http-contract) · [ADR-012](../adr/012-api-contract-generation.md)

Use TanStack Query with key scopes for identity, stock balance, movements, job details/readiness, counts/approval queues, dashboard/reports. On committed mutation invalidate and refetch affected queries, never optimistically change stock. Disable posting while in-flight; keep same operation key/payload for explicit retry. No automatic fresh-key retry; generic query retries only for safe GET/transient errors, not 401/403/409. Clear sensitive cache on logout/account switch/permission loss; capability mapping from current session only improves UX, backend authoritative. Browser form values for quantities remain strings; use exact decimal handling for UI previews and no floating-point authority. Error display includes line-level errors, stale review, forbidden, uncertain outcome and loading/empty states. Mock endpoints using these DTOs and synthetic data; contract tests compare mocks with generated spec.

## 13. Acceptance and traceability

Planned API integration tests must exercise actual PostgreSQL, authenticated test accounts, CSRF, HTTP response and persisted state. No tests have been executed by writing this document.

| Test | Scenario and expected result | Trace |
|---|---|---|
| API-T01 | Anonymous/disabled user cannot read or post; API returns JSON 401, no redirect | FR-AUTH-01/02; RBAC-T01/12 |
| API-T02 | Missing/invalid CSRF rejected; valid session alone cannot mutate | NFR-01 |
| API-T03 | OV lookup limited fields; direct job/history/report/export access denied | RBAC-T09 |
| API-T04 | SA cannot access business APIs without independent business role; self privilege grant denied | RBAC-T10/11 |
| API-T05 | Valid receipt posts 10; same key/payload replays exact committed result | FR-STK-01/08; DB-T05 |
| API-T06 | Changed payload/action with same key returns 409; original unchanged | BR-15; DB-T05 |
| API-T07 | Simulate lost response, recover own operation status; no cross-actor lookup or unauthorized replay | WF-09; DB-T15 |
| API-T08 | Multi-line invalid precision or reference rolls back all lines; no successful receipt | FR-STK-08; DB-T06 |
| API-T09 | Concurrent stock commands oversubscribe availability; at most valid quantity commits | DB-T04; BR-15 |
| API-T10 | Reserve 3 of 10, issue 2; H=8/R=1/A=7 and event links correct | DB-T03; UC-02/03 |
| API-T11 | Return/waste capacity enforced concurrently; post-issue waste has null posting | DB-T07; UC-04 |
| API-T12 | Unauthorized viewer and wrong-job reservation issue denied, no mutations | RBAC-T02/21; BR-04 |
| API-T13 | Count does not mutate; offsetting physical changes invalidate approval | DB-T08; UC-05 |
| API-T14 | Self-approval denied even combined roles; distinct approval posts once under replay/race | DB-T09; RBAC-T05–08 |
| API-T15 | Adjustment below reserved requires authorized reconciliation | BR-03/10; WF-05 |
| API-T16 | Closing/cancel releases outstanding reservations; new issues denied; verified historical return remains possible | DB-T12; RBAC-T14/15 |
| API-T17 | Unsafe correction rejected; valid compensation preserves original record | DB-T13; UC-13 |
| API-T18 | Opening zero establishes baseline; duplicate opening and invalid batch rejected atomically | DB-T10/11; WF-08 |
| API-T19 | Material unit history and archive rules prevent unsafe reinterpretation | FR-MAT-04; DB-T14 |
| API-T20 | Stale job/master update returns 409; permission revocation respected on subsequent request | RBAC-T19; NFR-01 |
| API-T21 | Historical reports reconstruct R not current reservation; exports match scoped filters | DB-T16; FR-RPT-02/04 |
| API-T22 | Audit scopes separated; sanitized errors/logs contain no secrets | RBAC-T22; FR-AUD-01/02 |
| API-T23 | Required DTO fields/union/decimal/nullable behavior agree with generated OpenAPI client | NFR-04; all UC |
| API-T24 | Under documented 1,000-material/50,000-movement, 10-user synthetic load, measure SRS p95 <=2s routine target | DB-T20; NFR-03 |
| API-T25 | Job exception approval executes only bound proposal, distinct actor, single decision, current state; no reusable bypass | BR-14; RP-D02; UC-10/11 |

Test every named permission key and route, including direct forbidden calls, malformed requests, restricted report totals, replay after grant revocation, data exposure and concurrency. Test session expiration, forced password change, secure enrollment and last-admin protections. Test optional routes only if implemented. Contract changes require update to relevant SRS/business rules/domain/DB documents, OpenAPI, generated clients and tests in same PR. Review API with frontend/backend before committing migration assumptions.

## 14. Decisions and implementation handoff

| ID | Decision / unresolved item | Required action |
|---|---|---|
| API-D01 | Exact decimal strings, string revisions, bounded pages/lines, explicit command routes | Team review; enforce OpenAPI and serializer tests |
| API-D02 | Durable actor/key receipts, canonicalization and operation recovery | Confirm stored response schema, retention and replay authorization in DB implementation |
| API-D03 | Cookie/CSRF and named accounts | Confirm session limits, secure reset channel and company account owner; security ADR |
| API-D04 | Gate 1 operational lookup and future Storekeeper/Supervisor scopes | Confirm exact supplier selection, recovery and job fields. Verify direct API denial and union behavior. |
| API-D05 | Physical count revision and independent Director approval | Confirm observation cadence, mobile review and count conflict cases. |
| API-D06 | Bound correction, job exception and waste/write-off workflows | Resolve evidence, authority, single decision and exact effects with IMS-028. |
| API-D07 | Mandatory manual opening, optional preview | Rehearse signed-count category batches, distinct approver and verified zero. |
| API-D08 | Current-day posting, delayed-entry policy and report cutoffs | Resolve Q-09/12, model separate timestamps and preserve replay before enabling. |
| API-D09 | Category/unit and admin editable revisions | Confirm exact DB mapping (version columns or equivalent optimistic token); no unguarded update |
| API-D10 | Supplier-scoped repeat delivery evidence | Decide Q-08 normalization, warning/block/override, supplier-less handling and historical migration. |

Use the [company decision register](../requirements/company-validation.md) for exact implementation gates, [UI workflows](../design/ui-ux-design.md) for presentation, and [Gate 1 verification](../testing/gate-1.md) for the current exercised contract. Run exact-commit integration checks for new authorization, evidence and date behavior.

## Revision history

| Version | Date | Description |
|---|---|---|
| 0.1.0 | 2026-12-01 | Proposed REST contract, DTO conventions, auth, scoped routes, idempotency, errors, frontend integration and planned tests. |
| 0.2.0 | 2026-12-06 | Reconciled proposed role, activation, receipt, disposition, reporting and late-entry contracts. |


### Receipt overstatement corrections (IMS-029 C1)

`GET /api/v1/stock/corrections/targets/movements/{movementId}` returns the scoped original receipt movement basis, reviewed versions, remaining correction quantity, and target token. The collection at `/api/v1/stock/corrections` supports stock-scoped detail and paginated `mine` and `review` queues with a status filter. `mine` requires the request grant. `review` requires the approval grant and the explicit Director appointment.

Create requests use `{ reason, evidence: { kind: "delivery", reference }, lines: [...] }`. Send exactly one line with `targetMovementId`, positive decimal-string `quantity`, `expectedTargetToken`, `expectedStockVersion`, `expectedPhysicalVersion`, `reservationTreatment: "none"`, and `reconciliationReference`. Approval requires `{ expectedVersion, reviewToken, reason }`. Rejection requires `{ expectedVersion, reason }`. All writes require CSRF, current permissions, and an actor-scoped `Idempotency-Key`.

An approval returns the posted movement and quantities with the original receipt still intact. A rejection leaves physical stock and reservations unchanged. On stale review, obtain fresh evidence before submitting a new request. Private delivery and reconciliation references stay within the scoped correction detail. [C1 decision and boundaries](../adr/031-receipt-overstatement-correction.md)
