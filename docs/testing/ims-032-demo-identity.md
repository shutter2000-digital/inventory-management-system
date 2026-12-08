# IMS-032 and IMS-033 local identity demo

The demo uses a separate PostgreSQL database named `ims_demo` on loopback. In the demo an administrator verifies a synthetic identity and copies a one-time link to a separate browser profile. The app sends no email. It restricts administrators and recipients to synthetic usernames beginning with `demo-`.

Role changes use a separate synthetic Management Approver. The signed approval binds the full replacement role set, account, version, reason, and approver. It expires after 15 minutes. The administrator reviews it before applying the change. The demo supports Factory Manager, Staff Viewer, and Operational Viewer grants and removals. The two demo operator accounts keep their seeded roles and are excluded from administrator-issued demo password links.

## Run the browser scenario

With the repository dependencies restored and Docker running, start a separate PowerShell process:

```powershell
powershell.exe -NoProfile -File scripts/test-demo-identity.ps1
```

The script starts a disposable PostgreSQL instance, applies migrations, bootstraps a synthetic administrator, seeds a separate synthetic Management Approver, and runs Playwright against the API and Vite on loopback. After the browser run, it verifies the approved grant and removal against PostgreSQL audit events and operation receipts, then removes the disposable stack. Ports 55932, 5092, and 5192 must be free.

## Demonstrate manually

1. Start a dedicated local PostgreSQL stack with a fresh `ims_demo` database. Configure the runtime and migration credentials as described in the [backend guide](../../backend/README.md).
2. Migrate, then bootstrap `demo-admin` using a generated temporary password. Apply `tests/e2e/fixtures/demo-role-approver.sql` as the database owner to create `demo-approver` on this fresh demo database. Both synthetic accounts start with the temporary password and must choose separate passwords on first sign-in. Run the API on loopback in `Development` with `Identity__DemoCredentialHandoff=true`. Run Vite on loopback with `VITE_IMS_DEMO_IDENTITY=true` and its API proxy pointing at the same local API.
3. Sign in as `demo-admin`, change the temporary password, and sign in again. In **Users and roles**, create an account with a `demo-` username. Open the account, choose **Create demo password link**, and confirm synthetic identity verification.
4. Copy the link into a separate browser profile, set a password, then return to the administrator profile. Refresh the account and activate it. Sign in as the newly enrolled staff member.
5. As the administrator, open the account's **Apply demo role approval** dialog and copy the account ID. Sign in as `demo-approver` in another profile, select **Approve demo roles**, review the account, select the approved role set, enter a reason, and copy the approval code.
6. In the administrator dialog, paste the approval code. Review the roles and approver, then apply the change. Sign in again as the staff member to see the new access. To remove a grant, have the approver review the updated account and approve a new role set.
7. Generate another link from the administrator profile. Redeem it in the staff profile with a new password. The previous session is revoked and the link cannot be reused.

Password links and approval codes stay out of application logs and audit evidence. The audit records the approval reference, named approver, account, role set, reason, timestamp, and executing administrator. The local option defaults off and stays unavailable in the production build, on other databases, and for non-demo accounts. The demo does not exercise the company email or assisted-recovery procedure. [Account administration decisions](../requirements/ims-032-account-administration.md)


## Local API contract

These endpoints exist only when the demo flag is enabled on loopback in Development with the dedicated `ims_demo` database. The normal OpenAPI contract stays unchanged. POST requests require the shared CSRF token. Credentials and signed proof travel in response bodies or POST bodies, and neither is included in audit details.

| Method and path under `/api/v1/auth` | Request | Response |
| --- | --- | --- |
| POST `/demo-credentials/{id}/issue` | `{ identityVerified: true }` from the synthetic administrator | `{ accountId, token }` |
| POST `/demo-credentials/complete` | `{ accountId, token, password }` | 204 on success |
| GET `/demo-roles/{id}` | Synthetic Management Approver | Reviewed account summary, including current role set and version |
| POST `/demo-roles/{id}/approve` | `{ expectedVersion, roleCodes, reason }` from the synthetic Management Approver | `{ proof }` for the exact replacement role set |
| POST `/demo-roles/{id}/preview` | `{ proof }` from a separate synthetic administrator | Approval reference, account ID, roles, approver username, reason and time |
| POST `/demo-roles/{id}/apply` | `{ proof }` from that administrator | Committed account summary. The approval reference is the durable operation key, and an exact retry by the same administrator returns the retained result. |
