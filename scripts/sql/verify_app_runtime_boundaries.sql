-- Run using the actual APP_DATABASE_CONNECTION_STRING (servicedesk_app).
\set ON_ERROR_STOP on

DO $$
DECLARE
    failed text[] := ARRAY[]::text[];
    item record;
BEGIN
    IF current_user <> 'servicedesk_app' THEN
        RAISE EXCEPTION 'Expected current_user=servicedesk_app, got %', current_user;
    END IF;
    IF current_database() <> 'servicedesk' THEN
        RAISE EXCEPTION 'Expected database servicedesk, got %', current_database();
    END IF;

    IF (SELECT rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls
        FROM pg_roles WHERE rolname = current_user) THEN
        failed := array_append(failed, 'application role has elevated role attributes');
    END IF;

    IF has_database_privilege(current_user, current_database(), 'CREATE')
       OR has_database_privilege(current_user, current_database(), 'TEMP') THEN
        failed := array_append(failed, 'application role has CREATE or TEMP database privilege');
    END IF;

    IF has_schema_privilege(current_user, 'public', 'CREATE') THEN
        failed := array_append(failed, 'application role can CREATE in public schema');
    END IF;

    IF NOT has_schema_privilege(current_user, 'public', 'USAGE') THEN
        failed := array_append(failed, 'application role lacks USAGE on public schema');
    END IF;

    IF EXISTS (
        SELECT 1
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public'
          AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f')
          AND pg_get_userbyid(c.relowner) = current_user
    ) THEN
        failed := array_append(failed, 'application role owns objects in public schema');
    END IF;

    IF NOT has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'SELECT')
       AND to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        failed := array_append(failed, 'application role lacks expected migration-history visibility check');
    END IF;

    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL
       AND (has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'INSERT')
         OR has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'UPDATE')
         OR has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'DELETE')) THEN
        failed := array_append(failed, 'application role can modify EF migration history');
    END IF;

    FOR item IN
        SELECT schemaname, tablename
        FROM pg_tables
        WHERE schemaname = 'public'
          AND tablename <> '__EFMigrationsHistory'
    LOOP
        IF NOT has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'SELECT')
           OR NOT has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'INSERT')
           OR NOT has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'UPDATE')
           OR NOT has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'DELETE')
           OR has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'TRUNCATE')
           OR has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'REFERENCES')
           OR has_table_privilege(current_user, format('%I.%I', item.schemaname, item.tablename), 'TRIGGER') THEN
            failed := array_append(failed, 'unexpected table privileges: ' || item.tablename);
        END IF;
    END LOOP;

    FOR item IN
        SELECT sequence_schema, sequence_name
        FROM information_schema.sequences
        WHERE sequence_schema = 'public'
    LOOP
        IF NOT has_sequence_privilege(current_user,
             format('%I.%I', item.sequence_schema, item.sequence_name), 'USAGE')
           OR NOT has_sequence_privilege(current_user,
             format('%I.%I', item.sequence_schema, item.sequence_name), 'SELECT')
           OR has_sequence_privilege(current_user,
             format('%I.%I', item.sequence_schema, item.sequence_name), 'UPDATE') THEN
            failed := array_append(failed, 'unexpected sequence privileges: ' || item.sequence_name);
        END IF;
    END LOOP;

    IF cardinality(failed) > 0 THEN
        RAISE EXCEPTION 'Application runtime boundary verification failed: %',
            array_to_string(failed, '; ');
    END IF;
END
$$;

\echo 'ALL APP RUNTIME BOUNDARY CHECKS PASSED'
