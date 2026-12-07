# ADR 027 — Account administration writes without enrollment or replay

- Status — Proposed for IMS-032 and IMS-033; awaiting reviewer and company review
- Date — 2026-12-07
- Applies to [IMS-032](https://github.com/shutter2000-digital/inventory-management-system/issues/32), [IMS-033](https://github.com/shutter2000-digital/inventory-management-system/issues/33), API-D03, Q-03d and ADR 010/011

## Context

`AccountSecurityChanges` already applied role and status changes under the security lock. It checked the actor's live grants, self-changes, the last active administrator, unknown roles and business-role approval evidence. It also revoked sessions and recorded a security audit event. No API used it. Two company decisions remain open. API-D03 has not approved how a new or reset password reaches staff (ADR 010). No reviewed source of business-role approval evidence exists (ADR 011). The API design also calls for account writes to use stored replay, but security audit events cannot reference operation receipts in the current schema.

## Decision

1. **Status and roles.** `POST /users/{id}/set-status` (`users.status.manage`) and `PUT /users/{id}/roles` (`users.roles.assign`) call `AccountSecurityChanges`. Each requires a reason (1–500 characters, no control characters) that is stored in the security audit event. `roleCodes` replaces the whole role set. `authorizationReference` is optional and only identifies a record for the approval source to verify. Every refusal returns `403 users.privilegeChangeDenied` with a `detail` the administrator can act on. Refusals include self-changes, the last active administrator, unknown or repeated roles, and business-role grants without verified evidence. A refusal also records the existing denial audit event.
2. **Business roles stay closed.** No `IBusinessRoleGrantApprovalSource` is registered, so granting any role other than System Administrator is refused. Removing roles and granting System Administrator need no business evidence.
3. **Revision guard instead of replay.** Both writes require `expectedVersion`, the authorization version shown in `UserDto.version`. The service compares it under the account lock and returns `409 resource.staleVersion` on a mismatch. A change increments the version. A retry after an uncertain result therefore cannot apply twice; the client reloads the account to see the outcome. These routes take no `Idempotency-Key` and store no operation receipt. That is a deliberate exception to the general mutation rule in API design §4 until security events can reference receipts.
4. **Creation without a credential.** `POST /users` (`users.create`) takes `{ username, displayName, reason }`. Usernames are 3–64 characters from letters, digits, `.`, `_` and `-`, starting with a letter or digit, which excludes email addresses. The account is created inactive, with no roles, no password and `mustChangePassword` set. It cannot sign in, because sign-in already refuses accounts without a password hash with equalized timing. A taken username returns `409 users.usernameTaken`. Creation records an `authorization.account.created` security event with the reason. An optional recovery `email` was added by [ADR 028](028-emailed-password-links.md). The planned `authorizationReference` field is omitted because no reviewed evidence source exists for creation.
5. **Enrollment visibility.** `UserDto.enrollmentPending` is true when no credential exists. Only that flag is projected; the hash itself is never read into the API.
6. **Superseded in part.** `POST /users/{id}/password-reset` and `POST /auth/complete-recovery` are specified by [ADR 028](028-emailed-password-links.md) as emailed one-time links. They stay off until the company approves email and an operator configures a sender.

## Consequences

- Administrators can create, activate, deactivate and change roles through the API and the IMS-033 screens, and every change is attributable in the security audit.
- A created account is unusable until someone uses a setup link (ADR 028). Where email links are not enabled, operators continue to use the existing bootstrap path only for the first administrator.
- Business roles can be granted only after an approval source is reviewed and configured. Until then, business grants need a reviewed operator procedure outside this API.
- Retries are safe but not transparent: a client sees `409` and must reload. Replayable account writes can follow if security events gain receipt references.

## Requires review

- Reviewer approval of the revision-guard exception to stored replay, and of the inactive, credential-less creation state.
- Company decisions on API-D03 (enrollment and reset delivery) and on the business-role approval evidence source.
