# ADR 025 — Separate business and security audit reads

- Status — Proposed for the IMS-036 backend; awaiting reviewer and company review
- Date — 2026-12-07
- Applies to [IMS-036](https://github.com/shutter2000-digital/inventory-management-system/issues/36), RP-D04 and Q-03f

## Context

`control.audit_events` holds business events, which commit with their operation receipt, and security events, such as sign-in, session, denial and account-authorization changes. The runtime role was insert-only on the table. Its migration test asserts that the runtime cannot select the raw table. Management Approver holds the seeded `audit.business.read` grant under the interim Q-03f policy, and System Administrator holds `audit.security.read`. Factory Manager access to business audit is disputed between Q-03 and Q-09 and remains unresolved. This change does not alter any grant.

## Decision

1. **Two read-only resources.** `GET /api/v1/audit/business` requires `audit.business.read`. `GET /api/v1/audit/security` requires `audit.security.read`. Each permission is checked by the endpoint policy and again in the handler. Neither permission implies the other. No POST, PUT, PATCH or DELETE route is mapped. The deny-by-default policy refuses method-mismatch requests with `403 auth.forbidden`.
2. **Scope views, not table access.** The migration owner creates `control.business_audit_events` and `control.security_audit_events` as `security_barrier` views filtered by scope. Each view projects only `id`, `actor_id`, `action`, `target_type`, `target_id`, `recorded_at`, `reason`, `correlation_id` and the three JSON columns. The scope and receipt columns are omitted. The runtime receives `SELECT` on the two views only. It stays insert-only on the table, and it cannot update, delete or insert through the views. Schema readiness checks both view grants. An index on `(scope, recorded_at, id)` supports newest-first paging.
3. **Bounded exact queries.** The endpoints use the shared list contract: `page`, `pageSize` (at most 100, maximum offset 100,000), `sort=recordedAt` and `direction`, with newest first by default and ties broken on the event UUID. They accept exact `actorId`, `action`, `targetType` and `targetId` filters, and a half-open UTC `from`/`to` range. Free-text `search`, unknown parameters, repeated parameters, malformed values and an empty range are rejected with `400 request.invalid`. Count and page run in one repeatable-read snapshot.
4. **Typed, redacted details.** Payload JSON passes through `AuditRedaction` before it leaves the API.
   - *Security* uses a closed allowlist. `before`/`after` are returned only as `{isActive, roleCodes}`, with upper-case role codes. `approvalReference` is at most 128 characters with no control characters. Every other key is withheld.
   - *Business* returns the recorded JSON object or array. Keys matching credential, session, recovery or contact patterns are removed at any depth (for example `password`, `token`, `secret`, `ticket`, `cookie`, `securityStamp`, `recovery`, `apiKey`, `credential`, `phone`, `email`, `contactName`, `address`). The job-closure state fingerprints `reviewToken` and `reviewedStateToken` are exempt. Related references are returned only as `{type, id}` pairs.
   - Each withheld value is listed in `redactions` as `{path, reason}`, with reason `sensitive`, `unrecognized` or `unreadable`. The value itself is never returned.
   - `correlationId` is the request's W3C trace ID as 32 lowercase hex characters, matching `traceId` in problem responses. It is stored in a `uuid` column but is generally not an RFC 4122 UUID, so the contract declares a pattern instead of `format: uuid`. IMS-037 browser checks found this when strict client validation rejected real business events.
   - Business actors expose `{id, displayName}`. Security actors add `username`, because the security reviewer administers accounts. Neither resource exposes the scope, the operation receipt, or account contact or credential fields.
5. **Writes unchanged.** Business audit events are still added by `PostgreSqlBusinessOperations` in the operation's transaction and checked by the receipt trigger. Security events still use their existing writers.

## Consequences and limits

- History is immutable through the API and the runtime role. As before, audit is not tamper-proof against database owners or administrators.
- Business snapshots are not yet per-action typed schemas. The key denylist is a safety net, not a substitute for commands recording only reviewed fields. Per-action DTOs, if wanted, are follow-up work.
- Account-administration security events will grow when the remaining IMS-032 mutation endpoints land. The allowlist already covers the current `authorization.account.changed` shape. Any new security payload field stays withheld until the allowlist is reviewed.
- Retention, export, privileged maintenance and the Factory Manager dispute need company agreement. IMS-037 owns any audit UI.

## Requires review

- Reviewer approval of runtime `SELECT` on the two scope views, which changes the earlier insert-only statement in the database design.
- Company confirmation of the Q-03f interim Management-only business audit grant, and of the redaction denylist and exemptions.
