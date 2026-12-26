-- Provision PostgreSQL roles and least-privilege grants for SupportFlow Staging/Production.
-- Run once as PostgreSQL admin (e.g. servicedesk) against the target application database:
--   psql -v ON_ERROR_STOP=1 \
--        -v migrator_password="$SERVICEDESK_MIGRATOR_PASSWORD" \
--        -v app_password="$SERVICEDESK_APP_PASSWORD" \
--        -U servicedesk -d servicedesk_staging \
--        -f scripts/sql/provision_postgres_roles.sql

\if :{?migrator_password}
\else
DO $$ BEGIN RAISE EXCEPTION 'ERROR: missing required psql variable -v migrator_password=...'; END $$;
\endif

\if :{?app_password}
\else
DO $$ BEGIN RAISE EXCEPTION 'ERROR: missing required psql variable -v app_password=...'; END $$;
\endif

BEGIN;

SELECT length(set_config('servicedesk.migrator_password', :'migrator_password', true)) AS migrator_pw_len;
SELECT length(set_config('servicedesk.app_password', :'app_password', true)) AS app_pw_len;

DO $$
DECLARE
    v_db_name text := current_database();
    v_migrator_pw text := current_setting('servicedesk.migrator_password', true);
    v_app_pw text := current_setting('servicedesk.app_password', true);
    v_membership record;
    v_fn record;
BEGIN
    IF v_db_name IN ('postgres', 'template0', 'template1') THEN
        RAISE EXCEPTION 'Refusing to provision SupportFlow roles inside system database "%". Connect to the target application database.', v_db_name;
    END IF;

    IF v_migrator_pw IS NULL OR btrim(v_migrator_pw) = '' THEN
        RAISE EXCEPTION 'migrator_password must not be empty.';
    END IF;

    IF v_app_pw IS NULL OR btrim(v_app_pw) = '' THEN
        RAISE EXCEPTION 'app_password must not be empty.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'servicedesk_migrator') THEN
        EXECUTE format(
            'ALTER ROLE servicedesk_migrator WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L',
            v_migrator_pw
        );
    ELSE
        EXECUTE format(
            'CREATE ROLE servicedesk_migrator WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L',
            v_migrator_pw
        );
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'servicedesk_app') THEN
        EXECUTE format(
            'ALTER ROLE servicedesk_app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L',
            v_app_pw
        );
    ELSE
        EXECUTE format(
            'CREATE ROLE servicedesk_app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L',
            v_app_pw
        );
    END IF;

    -- Ensure neither role inherits or holds membership in any other role.
    FOR v_membership IN
        SELECT r.rolname AS parent_role, m.rolname AS member_role
        FROM pg_auth_members am
        JOIN pg_roles r ON r.oid = am.roleid
        JOIN pg_roles m ON m.oid = am.member
        WHERE m.rolname IN ('servicedesk_migrator', 'servicedesk_app')
           OR r.rolname IN ('servicedesk_migrator', 'servicedesk_app')
    LOOP
        EXECUTE format('REVOKE %I FROM %I', v_membership.parent_role, v_membership.member_role);
    END LOOP;

    -- Lock down database and public schema defaults from PUBLIC.
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', v_db_name);
    REVOKE ALL ON SCHEMA public FROM PUBLIC;

    -- Configure migration role: owns schema public, can connect and use temp objects for migrations.
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM servicedesk_migrator', v_db_name);
    EXECUTE format('GRANT CONNECT, TEMP ON DATABASE %I TO servicedesk_migrator', v_db_name);
    ALTER SCHEMA public OWNER TO servicedesk_migrator;
    GRANT ALL ON SCHEMA public TO servicedesk_migrator;
    EXECUTE format('ALTER ROLE servicedesk_migrator IN DATABASE %I SET search_path = public', v_db_name);

    -- Configure runtime role: CONNECT + schema USAGE only, no CREATE, no TEMP, no DDL.
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM servicedesk_app', v_db_name);
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO servicedesk_app', v_db_name);
    REVOKE ALL ON SCHEMA public FROM servicedesk_app;
    GRANT USAGE ON SCHEMA public TO servicedesk_app;
    EXECUTE format('ALTER ROLE servicedesk_app IN DATABASE %I SET search_path = public', v_db_name);

    -- Install required extensions as the provisioning admin; migration role has no database CREATE permission.
    CREATE EXTENSION IF NOT EXISTS vector WITH SCHEMA public;
    CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

    -- Idempotent grants on any objects that already exist in schema public.
    REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC, servicedesk_app;
    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO servicedesk_app;

    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM PUBLIC, servicedesk_app;
    END IF;

    REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC, servicedesk_app;
    GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO servicedesk_app;

    FOR v_fn IN
        SELECT format('%I.%I(%s)', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid)) AS fqsig
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND NOT EXISTS (
        SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.classid = 'pg_proc'::regclass AND d.deptype = 'e'
          )
    LOOP
        EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC, servicedesk_app', v_fn.fqsig);
    END LOOP;
    GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO servicedesk_app;

    -- Default privileges for future tables/sequences/functions created by servicedesk_migrator.
    ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
        REVOKE ALL ON TABLES FROM PUBLIC;
    ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
        GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO servicedesk_app;

    ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
        REVOKE ALL ON SEQUENCES FROM PUBLIC;
    ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
        GRANT USAGE, SELECT ON SEQUENCES TO servicedesk_app;

    ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
        REVOKE ALL ON FUNCTIONS FROM PUBLIC;
    ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public
        GRANT EXECUTE ON FUNCTIONS TO servicedesk_app;
END
$$;

COMMIT;
