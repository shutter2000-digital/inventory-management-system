\set ON_ERROR_STOP on
-- Run as the owner of a fresh, dedicated development database on a direct endpoint.
-- Database roles are scoped to the branch. Existing roles cause this transaction to fail.
SELECT current_database() AS database \gset

BEGIN;
CREATE ROLE ims_migrator NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
CREATE ROLE ims_runtime NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;

REVOKE CONNECT, TEMPORARY ON DATABASE :"database" FROM PUBLIC;
GRANT CONNECT, CREATE ON DATABASE :"database" TO ims_migrator;
GRANT CONNECT ON DATABASE :"database" TO ims_runtime;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO ims_migrator;
GRANT USAGE ON SCHEMA public TO ims_runtime;
COMMIT;

-- In an interactive psql session as the same owner, set distinct passwords with
-- \password ims_migrator and \password ims_runtime before enabling LOGIN on each.
