\set ON_ERROR_STOP on
\if :{?ims_apply}
\else
  \set ims_apply false
\endif
\if :{?ims_dev_host}
\else
  \set ims_dev_host ''
\endif
\if :{?ims_dev_database}
\else
  \set ims_dev_database ''
\endif

-- Review infra/neon-role-hardening.md before supplying ims_apply=true.
-- Use psql over TCP with the endpoint and database selected in the Neon Console.
\if :ims_apply
  BEGIN;
  SELECT (:'HOST' = :'ims_dev_host' AND :'ims_dev_host' <> ''
      AND :'HOST' NOT LIKE '%-pooler.%' AND current_database() = :'ims_dev_database'
      AND current_user = session_user AND current_user NOT IN ('ims_runtime', 'ims_migrator')) AS ims_target_ok \gset
  \if :ims_target_ok
  \else
    DO $$ BEGIN RAISE EXCEPTION 'Expected the specified dedicated development endpoint and database, connected as its authorized operator.'; END $$;
  \endif
\else
  BEGIN READ ONLY;
\endif

-- Show flags and every effective membership before changing privileges.
SELECT rolname, rolcanlogin, rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls, rolinherit
FROM pg_catalog.pg_roles WHERE rolname IN ('ims_runtime', 'ims_migrator') ORDER BY rolname;

SELECT service.rolname AS service_role, granted.rolname AS reachable_role,
       pg_has_role(service.oid, granted.oid, 'USAGE') AS inherits,
       pg_has_role(service.oid, granted.oid, 'SET') AS can_assume
FROM pg_catalog.pg_roles service CROSS JOIN pg_catalog.pg_roles granted
WHERE service.rolname IN ('ims_runtime', 'ims_migrator') AND service.oid <> granted.oid
  AND pg_has_role(service.oid, granted.oid, 'MEMBER')
ORDER BY service_role, reachable_role;

SELECT datname, pg_get_userbyid(datdba) AS database_owner,
       has_database_privilege('ims_runtime', oid, 'CONNECT') AS runtime_can_connect,
       has_database_privilege('ims_runtime', oid, 'CREATE') AS runtime_can_create,
       has_database_privilege('ims_runtime', oid, 'TEMPORARY') AS runtime_can_create_temp,
       has_database_privilege('ims_migrator', oid, 'CONNECT') AS migrator_can_connect,
       has_database_privilege('ims_migrator', oid, 'CREATE') AS migrator_can_create
FROM pg_catalog.pg_database WHERE datallowconn AND NOT datistemplate ORDER BY datname;

\if :ims_apply
  -- PostgreSQL requires elevated authority to change SUPERUSER, REPLICATION or BYPASSRLS.
  -- Stop if either role has one directly, or if ownership would bypass the runtime allowlist.
  DO $$ BEGIN
    IF (SELECT count(*) FROM pg_catalog.pg_roles WHERE rolname IN ('ims_runtime', 'ims_migrator')
        AND rolcanlogin AND NOT (rolsuper OR rolreplication OR rolbypassrls)) <> 2 THEN
      RAISE EXCEPTION 'Review missing, non-login or unexpectedly privileged service roles before proceeding.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_shdepend
        WHERE refclassid = 'pg_catalog.pg_authid'::regclass AND refobjid = 'ims_runtime'::regrole AND deptype = 'o') THEN
      RAISE EXCEPTION 'ims_runtime owns objects. Review and transfer each affected IMS object separately.';
    END IF;
  END $$;

  SELECT to_regrole('neon_superuser') IS NOT NULL AS ims_neon_admin_role_exists \gset
  \if :ims_neon_admin_role_exists
    REVOKE neon_superuser FROM ims_runtime, ims_migrator RESTRICT;
  \endif
  ALTER ROLE ims_runtime NOCREATEDB NOCREATEROLE NOINHERIT;
  ALTER ROLE ims_migrator NOCREATEDB NOCREATEROLE NOINHERIT;

  REVOKE ALL ON DATABASE :"ims_dev_database" FROM ims_runtime;
  REVOKE CREATE, TEMPORARY ON DATABASE :"ims_dev_database" FROM PUBLIC;
  GRANT CONNECT ON DATABASE :"ims_dev_database" TO ims_runtime, ims_migrator;
  GRANT CREATE ON DATABASE :"ims_dev_database" TO ims_migrator;
  REVOKE ALL ON SCHEMA public, identity, ims, control FROM ims_runtime;
  REVOKE CREATE ON SCHEMA public, identity, ims, control FROM PUBLIC;
  GRANT USAGE ON SCHEMA public, identity, control TO ims_runtime;
  GRANT USAGE, CREATE ON SCHEMA public TO ims_migrator;
\endif

-- Compare effective rights against the EF migration allowlist. Preserve object grants
-- managed by EF. Unexpected grants or owners require an individually reviewed correction.
WITH expected(schema_name, table_name, operations) AS (
    VALUES ('public', '__EFMigrationsHistory', ARRAY['SELECT']),
           ('identity', 'users', ARRAY['SELECT', 'INSERT', 'UPDATE']),
           ('identity', 'roles', ARRAY['SELECT']),
           ('identity', 'user_roles', ARRAY['SELECT', 'INSERT', 'DELETE']),
           ('identity', 'admin_bootstrap', ARRAY['SELECT', 'INSERT']),
           ('identity', 'sessions', ARRAY['SELECT', 'INSERT']),
           ('identity', 'permissions', ARRAY['SELECT']),
           ('identity', 'role_permissions', ARRAY['SELECT']),
           ('control', 'audit_events', ARRAY['INSERT'])
), relations AS (
    SELECT c.oid, c.relowner, n.nspname AS schema_name, c.relname AS table_name,
           c.relkind, COALESCE(e.operations, ARRAY[]::text[]) AS operations
    FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
    LEFT JOIN expected e ON e.schema_name = n.nspname AND e.table_name = c.relname
    WHERE left(n.nspname, 3) <> 'pg_' AND n.nspname <> 'information_schema'
      AND c.relkind IN ('r', 'p', 'v', 'm', 'f', 'S')
), violations AS (
    SELECT format('elevated flags or disabled login on %I', rolname) AS issue
    FROM pg_catalog.pg_roles WHERE rolname IN ('ims_runtime', 'ims_migrator')
      AND (NOT rolcanlogin OR rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
    UNION ALL
    SELECT format('membership for %I in %I', pg_get_userbyid(member), pg_get_userbyid(roleid))
    FROM pg_catalog.pg_auth_members WHERE member IN ('ims_runtime'::regrole, 'ims_migrator'::regrole)
    UNION ALL
    SELECT 'runtime owns an object'
    WHERE EXISTS (SELECT 1 FROM pg_catalog.pg_shdepend
        WHERE refclassid = 'pg_catalog.pg_authid'::regclass AND refobjid = 'ims_runtime'::regrole AND deptype = 'o')
    UNION ALL
    SELECT 'runtime database CONNECT, CREATE or TEMPORARY differs from policy'
    WHERE NOT has_database_privilege('ims_runtime', current_database(), 'CONNECT')
      OR has_database_privilege('ims_runtime', current_database(), 'CONNECT WITH GRANT OPTION')
      OR has_database_privilege('ims_runtime', current_database(), 'CREATE,TEMPORARY')
    UNION ALL
    SELECT format('runtime can create schemas in another database %I', datname)
    FROM pg_catalog.pg_database
    WHERE datallowconn AND NOT datistemplate AND datname <> current_database()
      AND has_database_privilege('ims_runtime', oid, 'CREATE')
    UNION ALL
    SELECT format('runtime schema rights differ on %I', nspname)
    FROM pg_catalog.pg_namespace
    WHERE left(nspname, 3) <> 'pg_' AND nspname <> 'information_schema'
      AND (has_schema_privilege('ims_runtime', oid, 'CREATE')
        OR has_schema_privilege('ims_runtime', oid, 'USAGE WITH GRANT OPTION')
        OR has_schema_privilege('ims_runtime', oid, 'USAGE') IS DISTINCT FROM (nspname IN ('public', 'identity', 'control')))
    UNION ALL
    SELECT format('missing expected table %I.%I', e.schema_name, e.table_name)
    FROM expected e LEFT JOIN relations r USING (schema_name, table_name) WHERE r.oid IS NULL
    UNION ALL
    SELECT format('runtime %s on %I.%I differs from allowlist', p.operation, r.schema_name, r.table_name)
    FROM relations r CROSS JOIN (VALUES ('SELECT'), ('INSERT'), ('UPDATE'), ('DELETE'), ('TRUNCATE'), ('REFERENCES'), ('TRIGGER'), ('MAINTAIN')) p(operation)
    WHERE r.relkind <> 'S' AND (
      has_table_privilege('ims_runtime', r.oid, p.operation) IS DISTINCT FROM (p.operation = ANY(r.operations))
      OR has_table_privilege('ims_runtime', r.oid, p.operation || ' WITH GRANT OPTION'))
    UNION ALL
    SELECT format('runtime %s on %I.%I.%I differs from allowlist', p.operation, r.schema_name, r.table_name, a.attname)
    FROM relations r JOIN pg_catalog.pg_attribute a ON a.attrelid = r.oid AND a.attnum > 0 AND NOT a.attisdropped
    CROSS JOIN (VALUES ('SELECT'), ('INSERT'), ('UPDATE'), ('REFERENCES')) p(operation)
    WHERE r.relkind <> 'S' AND (
      has_column_privilege('ims_runtime', r.oid, a.attnum, p.operation) IS DISTINCT FROM
        (p.operation = ANY(r.operations) OR (r.schema_name = 'identity' AND r.table_name = 'sessions'
          AND p.operation = 'UPDATE' AND a.attname IN ('last_seen_at', 'idle_expires_at', 'revoked_at', 'revoked_reason')))
      OR has_column_privilege('ims_runtime', r.oid, a.attnum, p.operation || ' WITH GRANT OPTION'))
    UNION ALL
    SELECT format('runtime sequence privileges on %I.%I', r.schema_name, r.table_name)
    FROM relations r WHERE CASE WHEN r.relkind = 'S' THEN has_sequence_privilege('ims_runtime', r.oid, 'USAGE,SELECT,UPDATE') ELSE false END
    UNION ALL
    SELECT 'default table or sequence grants to runtime or PUBLIC'
    WHERE EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl d CROSS JOIN LATERAL aclexplode(d.defaclacl) p
        WHERE d.defaclobjtype IN ('r', 'S') AND p.grantee IN (0, 'ims_runtime'::regrole))
    UNION ALL
    SELECT format('runtime can invoke SECURITY DEFINER routine %I.%I', n.nspname, p.proname)
    FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
    WHERE n.nspname IN ('ims', 'identity', 'control', 'public') AND p.prosecdef
      AND has_function_privilege('ims_runtime', p.oid, 'EXECUTE')
    UNION ALL
    SELECT 'migrator lacks database or public schema creation access'
    WHERE NOT (has_database_privilege('ims_migrator', current_database(), 'CONNECT')
      AND has_database_privilege('ims_migrator', current_database(), 'CREATE')
      AND has_schema_privilege('ims_migrator', 'public', 'CREATE'))
    UNION ALL
    SELECT format('migrator does not own IMS schema %I', nspname)
    FROM pg_catalog.pg_namespace WHERE nspname IN ('ims', 'identity', 'control') AND nspowner <> 'ims_migrator'::regrole
    UNION ALL
    SELECT format('migrator does not own IMS object %I.%I', r.schema_name, r.table_name)
    FROM relations r WHERE r.relowner <> 'ims_migrator'::regrole
      AND (r.schema_name IN ('ims', 'identity', 'control') OR (r.schema_name = 'public' AND r.table_name = '__EFMigrationsHistory'))
)
SELECT count(*) = 0 AS ims_verified, COALESCE(string_agg(issue, E'\n' ORDER BY issue), 'none') AS ims_violations
FROM violations \gset

\echo 'Privilege differences:'
\echo :ims_violations
\if :ims_apply
  \if :ims_verified
    COMMIT;
  \else
    ROLLBACK;
    DO $$ BEGIN RAISE EXCEPTION 'The effective privilege audit failed. The role changes were rolled back.'; END $$;
  \endif
\else
  ROLLBACK;
\endif
