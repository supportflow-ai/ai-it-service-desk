-- Post-migration lockdown for SupportFlow Staging/Production.
-- Run as servicedesk_migrator (or PostgreSQL admin) immediately after each `ServiceDesk.Migrator migrate`:
--   psql -v ON_ERROR_STOP=1 -U servicedesk_migrator -d servicedesk_staging -f scripts/sql/lockdown_post_migrate.sql

BEGIN;

DO $$
DECLARE
    v_fn record;
BEGIN
    REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
    REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;
    FOR v_fn IN
        SELECT format('%I.%I(%s)', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid)) AS fqsig
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND NOT EXISTS (
        SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.classid = 'pg_proc'::regclass AND d.deptype = 'e'
          )
    LOOP
        EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC', v_fn.fqsig);
    END LOOP;

    REVOKE TRUNCATE, REFERENCES, TRIGGER ON ALL TABLES IN SCHEMA public FROM servicedesk_app;
    REVOKE UPDATE ON ALL SEQUENCES IN SCHEMA public FROM servicedesk_app;

    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM PUBLIC, servicedesk_app;
    END IF;
END
$$;

COMMIT;
