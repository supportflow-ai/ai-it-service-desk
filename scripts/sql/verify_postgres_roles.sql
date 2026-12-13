-- Run as servicedesk_migrator after migrations, lockdown and application role seeding.
\set ON_ERROR_STOP on

DO $$
DECLARE
    failed text[] := ARRAY[]::text[];
    role_record record;
BEGIN
    IF current_user <> 'servicedesk_migrator' THEN
        RAISE EXCEPTION 'Expected current_user=servicedesk_migrator, got %', current_user;
    END IF;
    IF current_database() <> 'servicedesk' THEN
        RAISE EXCEPTION 'Expected database servicedesk, got %', current_database();
    END IF;

    FOR role_record IN
        SELECT rolname, rolsuper, rolcreatedb, rolcreaterole, rolreplication,
               rolbypassrls, rolcanlogin
        FROM pg_roles
        WHERE rolname IN ('servicedesk_migrator', 'servicedesk_app')
    LOOP
        IF NOT role_record.rolcanlogin OR role_record.rolsuper OR role_record.rolcreatedb
           OR role_record.rolcreaterole OR role_record.rolreplication OR role_record.rolbypassrls THEN
            failed := array_append(failed, role_record.rolname || ' has unsafe role attributes');
        END IF;
    END LOOP;

    IF (SELECT count(*) FROM pg_roles
        WHERE rolname IN ('servicedesk_migrator', 'servicedesk_app')) <> 2 THEN
        failed := array_append(failed, 'one or both dedicated roles are missing');
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_namespace
        WHERE nspname = 'public'
          AND nspowner = (SELECT oid FROM pg_roles WHERE rolname = 'servicedesk_migrator')
    ) THEN
        failed := array_append(failed, 'servicedesk_migrator must own schema public');
    END IF;

    IF has_database_privilege('servicedesk_app', current_database(), 'CREATE')
       OR has_database_privilege('servicedesk_app', current_database(), 'TEMP') THEN
        failed := array_append(failed, 'servicedesk_app has CREATE or TEMP on database');
    END IF;

    IF has_schema_privilege('servicedesk_app', 'public', 'CREATE') THEN
        failed := array_append(failed, 'servicedesk_app can CREATE in public schema');
    END IF;

    IF NOT has_schema_privilege('servicedesk_app', 'public', 'USAGE') THEN
        failed := array_append(failed, 'servicedesk_app lacks USAGE on public schema');
    END IF;

    IF NOT has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'SELECT')
       OR has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'INSERT')
       OR has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'UPDATE')
       OR has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'DELETE') THEN
        failed := array_append(failed, 'EF migration history is not read-only/hidden from app role');
    END IF;

    IF cardinality(failed) > 0 THEN
        RAISE EXCEPTION 'PostgreSQL role verification failed: %', array_to_string(failed, '; ');
    END IF;
END
$$;

\echo 'ALL POSTGRES ROLE CHECKS PASSED'
