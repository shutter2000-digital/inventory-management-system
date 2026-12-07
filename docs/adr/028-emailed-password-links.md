# ADR 028 — Emailed one-time password setup and reset links

- Status — Proposed for IMS-032 and IMS-033; awaiting reviewer and company review
- Date — 2026-12-07
- Applies to [IMS-032](https://github.com/shutter2000-digital/inventory-management-system/issues/32), [IMS-033](https://github.com/shutter2000-digital/inventory-management-system/issues/33), API-D03 and ADRs 010 and 027

## Context

ADR 027 left a created account unable to sign in, because API-D03 had not chosen how a new or reset password reaches staff. The project owner has proposed email as that channel. This ADR records how the email link works. The feature stays off until the company approves it and an operator configures a sender. Q-03 still needs to name who may hold `users.password.reset` and which mailbox each person uses.

## Decision

1. **Recovery email.** Each account has an optional recovery email in the existing Identity `Email` column. `POST /users` accepts an optional `email`, and `PUT /users/{id}/email` (`users.password.reset`, `expectedVersion`, reason) sets or removes it (`null`). The server trims and lower-cases one plain address of up to 254 characters whose host contains a dot. It rejects display names and lists. Reads return only `recoveryEmailHint`, the first character and the domain (`s•••@example.com`), never the address. A change increments the version, signs the account out, withdraws any open link and records `authorization.account.emailChanged` or `emailRemoved`. An administrator cannot change their own address.
2. **Issuing a link.** `POST /users/{id}/password-reset` (`users.password.reset`, reason) issues a link only for another active account with a recovery email. It sends a setup link when the account has no password and a reset link otherwise. The server generates a 256-bit random secret and stores only its SHA-256 hash in `identity.recovery_tokens`, with purpose, issuer, issue time and expiry (setup 72 hours and reset 1 hour by default). A new link withdraws any open one, and at most one link per account is open (unique partial index). The response is `202 { purpose, expiresAt }` and never contains the secret. Issuing does not change the current password, so a request alone cannot lock anyone out. The audit records `auth.recovery.enrollmentIssued` or `resetIssued` with the reason.
3. **Delivery.** A plain-text email links to `{PublicBaseUrl}/recover#token={secret}`. The secret sits in the URL fragment, which browsers do not send to servers or in `Referer` headers. The page reads it once and removes it from the address bar. If sending fails, the link is withdrawn, `auth.recovery.deliveryFailed` is audited and the API returns `502 recovery.deliveryFailed`. Refusals are `409 recovery.accountInactive`, `409 recovery.emailMissing` and `403 users.privilegeChangeDenied` for your own account.
4. **Completion.** `POST /auth/complete-recovery` is public, CSRF-protected and rate-limited per IP with the sign-in policy. It takes `{ token, newPassword }`. Under a row lock it accepts only an open, unexpired link for an active account. Anything else returns `400 recovery.invalidToken` with equal password-hashing work and audits `auth.recovery.failed`. A password the Identity policy rejects returns `400 request.invalid` on `newPassword` and leaves the link open. Success sets the password, clears `mustChangePassword` and lockout, marks the email confirmed, consumes the link, increments the version, revokes every session of the account, clears this browser's cookies and audits `auth.recovery.enrollmentCompleted` or `resetCompleted`. The person then signs in.
5. **Off by default.** `Identity:Recovery:Enabled` is false. When it is off, issuing returns `503 recovery.unavailable` and completion returns `404 resource.notFound`, the same as an absent route. Enabling it needs an HTTPS `PublicBaseUrl` (loopback HTTP only for development), a `FromAddress`, and either an SMTP host or a development pickup directory. Startup validation refuses an enabled but incomplete configuration. SMTP credentials come only from environment configuration.
6. **Storage and grants.** The runtime role may select and insert recovery tokens and update only `consumed_at` and `revoked_at`. It cannot delete tokens or change hashes or expiry. Schema readiness checks these grants.

## Consequences

- Administrators can enroll new staff and reset forgotten passwords without seeing or handling any password.
- Mailbox security becomes part of account security: anyone who controls the recovery mailbox while a link is open can set the password. Short lifetimes, single open links, session revocation and audit events limit the impact, but do not remove it.
- No automated tests send real email. Integration tests replace the sender with an in-memory capture. The disposable browser stack leaves the feature off and checks only the refused path.
- Tokens are not purged. A retention job can follow once Q-10 sets retention for security records.

## Requires review

- Company approval of email as the API-D03 channel, the link lifetimes, the sender address and the SMTP relay.
- Q-03: who holds `users.password.reset`, and whether personal or shared mailboxes are acceptable for shared-workstation staff.
- Reviewer approval of the token storage, the runtime grants and the public completion route.
