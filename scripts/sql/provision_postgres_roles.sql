-- Provision the dedicated migration and application roles for a fresh database.
-- Run as the PostgreSQL cluster/database administrator against the target database:
--   psql -X -v ON_ERROR_STOP=1 -U servicedesk -d servicedesk -f scripts/sql/provision_postgres_roles.sql
-- Passwords are prompted silently and never stored in this file or shell history.

\set ON_ERROR_STOP on
\prompt -s 'Password for servicedesk_migrator: ' migrator_password
\prompt -s 'Password for servicedesk_app: ' app_password

SELECT format('CREATE ROLE servicedesk_migrator LOGIN PASSWORD %L', :'migrator_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'servicedesk_migrator')
\gexec
ALTER ROLE servicedesk_migrator
    WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS
    PASSWORD :'migrator_password';

SELECT format('CREATE ROLE servicedesk_app LOGIN PASSWORD %L', :'app_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'servicedesk_app')
\gexec
ALTER ROLE servicedesk_app
    WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS
    PASSWORD :'app_password';

-- Remove implicit database-wide privileges and grant only connection access.
REVOKE ALL PRIVILEGES ON DATABASE servicedesk FROM PUBLIC;
GRANT CONNECT ON DATABASE servicedesk TO servicedesk_migrator, servicedesk_app;
REVOKE TEMPORARY, CREATE ON DATABASE servicedesk FROM servicedesk_migrator, servicedesk_app;

-- The migrator owns the application schema and all objects created by EF migrations.
ALTER SCHEMA public OWNER TO servicedesk_migrator;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO servicedesk_migrator;
GRANT USAGE ON SCHEMA public TO servicedesk_app;
REVOKE CREATE ON SCHEMA public FROM servicedesk_app;

-- Existing objects (normally none on a fresh database) follow the same boundary.
REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA public FROM PUBLIC;
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO servicedesk_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO servicedesk_app;

-- Future objects created by the migrator receive only the runtime permissions.
ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
    REVOKE ALL ON TABLES FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO servicedesk_app;
ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
    REVOKE ALL ON SEQUENCES FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO servicedesk_app;
ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
    REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
    GRANT EXECUTE ON FUNCTIONS TO servicedesk_app;

-- Function execution for any already-existing application functions.
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA public FROM PUBLIC;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO servicedesk_app;

\echo 'PostgreSQL roles provisioned. Run migrations as servicedesk_migrator.'
