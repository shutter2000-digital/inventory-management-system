# Neon development role hardening

The supplied catalog inspection found `CREATEDB`, `CREATEROLE`, and `neon_superuser` membership on both IMS service roles. The [fresh role provisioning script](postgres/neon-roles.sql) creates SQL roles without those attributes or memberships, and fails if the roles already exist. Neon grants `neon_superuser` membership when roles are provisioned using its Console, API, or default CLI role creation. This matches the reported memberships and is a likely origin, but the provisioning history and source of the direct attributes remain unverified. `neon_superuser` carries broad inherited privileges, including read and write access to all data through predefined roles. [Neon role management](https://neon.com/docs/manage/roles#the-neon_superuser-role)

Revoking individual database grants or setting `NOINHERIT` alone leaves other paths to access. Check direct attributes, membership chains, `SET ROLE`, database ownership, object ownership, `PUBLIC` grants, default privileges, and effective table and column ACLs. PostgreSQL role attributes such as `CREATEDB` and `CREATEROLE` are separate from ordinary inherited object grants. [PostgreSQL role membership](https://www.postgresql.org/docs/18/role-membership.html)

## Review on an authorized development target

1. Use a dedicated development branch with synthetic data. In the Neon Console verify the branch, target database and exact direct hostname. Confirm that the application connections use separate roles and that an authorized owner can manage their memberships. PostgreSQL cannot establish the Neon branch name from the database name or catalog alone. Start with an operator and rollback/recovery path independent from the two service roles.
2. Apply the reviewed EF migrations explicitly on that development target using its migrator. Run the [hardening script](postgres/neon-auth-role-hardening.sql) using psql on the verified endpoint without `ims_apply` first. It runs a read-only audit, checks reachable memberships and effective rights, and reports differences from the IMS-007 grants. Objects from an unapplied migration appear as differences. Inspect direct membership grantors if the operator's authority is uncertain.

   ```sql
   SELECT roleid::regrole AS granted_role, member::regrole AS service_role,
          grantor::regrole, admin_option, inherit_option, set_option
   FROM pg_catalog.pg_auth_members
   WHERE member IN ('ims_runtime'::regrole, 'ims_migrator'::regrole);
   ```

3. Review any mismatched owners and ACLs before applying changes. The script stops if the runtime owns any objects. If ownership is wrong, prepare explicit database, schema and object ownership changes for review, and validate them individually on the development branch. The migrator needs ownership of the IMS schemas, the IMS relations and the migration history table, plus `CONNECT` and database-local `CREATE` on the target database and `USAGE, CREATE` on `public`. A separately managed database owner can retain ownership. Check unexpected direct grants individually because the script preserves the object ACLs managed by EF. Review connections allowed by `PUBLIC` on other branch databases with the owner of those databases. The script changes grants in the selected database.
4. From the authorized development branch connection, apply the reviewed transaction. Set `ims_dev_host` and `ims_dev_database` to the values independently verified in the control plane. The script checks that they match the psql connection, rejects pooled connections and service-role operators and aborts on differences. The confirmation values guard against an accidental wrong connection, but they do not identify a Neon branch.

   ```sql
   \set ims_dev_host '<verified-development-direct-host>'
   \set ims_dev_database '<verified-development-database>'
   \set ims_apply true
   \i infra/postgres/neon-auth-role-hardening.sql
   \unset ims_apply
   ```

5. Verify the effective audit again and open new connections under each service role. Verify the migration history, schema readiness, sign-in, session renewal/revocation, password change and security-event inserts with synthetic accounts. Verify runtime application DDL denial and that unsupported direct table access is denied, for example `DELETE` on `identity.sessions` and `SELECT` on `control.audit_events`. Verify that the migrator can perform a disposable schema migration. Recycle pools when changing roles and rerun the audit. Keep redacted evidence for review.

## Expected result and provider limitations

- Both service roles have `LOGIN` and lack superuser, replication, `BYPASSRLS`, `CREATEDB`, `CREATEROLE` and role memberships. The runtime owns no objects and lacks database/schema creation or temporary table access. It has `CONNECT` and schema `USAGE` for `public`, `identity` and `control` in the target database.
- EF grants runtime `SELECT` on migration history and predefined roles, permissions, and role mappings. It grants `SELECT, INSERT, UPDATE` on users and `SELECT, INSERT` on bootstrap rows. Account memberships permit `SELECT, INSERT, DELETE` for guarded account transitions. Sessions permit `SELECT, INSERT` and updates to `last_seen_at`, `idle_expires_at`, `revoked_at` and `revoked_reason`. Audit events permit `INSERT`. The allowlist excludes permission or bundle writes, session deletion, audit reads, sequence grants, security-definer access and future-table privileges. Apply the IMS-008 migration on the verified development target before auditing this allowlist.
- Neon reserves its managed administrator and internal roles. The plan removes service-role membership, while Neon maintains the managed roles. PostgreSQL requires the appropriate privilege and grant authority to revoke membership or alter role attributes. If Neon rejects the change or the grantor cannot be authorized, leave the transaction rolled back. Use a fresh dedicated development branch and provision the service roles with SQL using [the role setup](README.md#set-up-a-neon-development-branch). A reviewed replacement-role cutover is another option if existing role names cannot be reused. Update the hardcoded grant targets in the migration contract through a reviewed change before using alternate names. Neon’s generic read-write CLI profile grants broader database privileges than this allowlist. [Neon roles](https://neon.com/docs/manage/roles) · [PostgreSQL REVOKE](https://www.postgresql.org/docs/18/sql-revoke.html)

The reported production-branch findings remain an operator decision. Obtain separate authorization and review for any live role, ownership or database change. Managed endpoint role hardening needs independent verification on an authorized Neon development branch. A disposable local PostgreSQL instance can verify SQL semantics and the application grant contract, while provider-specific grant restrictions require Neon verification.
