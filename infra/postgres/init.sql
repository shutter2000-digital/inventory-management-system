\getenv database POSTGRES_DB
\getenv migration_password IMS_POSTGRES_MIGRATOR_PASSWORD
\getenv runtime_password IMS_POSTGRES_RUNTIME_PASSWORD

BEGIN;
CREATE ROLE ims_migrator LOGIN PASSWORD :'migration_password';
CREATE ROLE ims_runtime LOGIN PASSWORD :'runtime_password';
ALTER DATABASE :"database" OWNER TO ims_migrator;
REVOKE CONNECT, TEMPORARY ON DATABASE :"database" FROM PUBLIC;
GRANT CONNECT ON DATABASE :"database" TO ims_runtime;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;

-- The EF migration history is the only application table in public.
ALTER DEFAULT PRIVILEGES FOR ROLE ims_migrator IN SCHEMA public
  GRANT SELECT ON TABLES TO ims_runtime;
COMMIT;
