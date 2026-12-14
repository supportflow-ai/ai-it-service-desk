-- Post-migration lockdown for SupportFlow Staging/Production.
-- Run as servicedesk_migrator (or PostgreSQL admin) immediately after each `ServiceDesk.Migrator migrate`:
--   psql -v ON_ERROR_STOP=1 -U servicedesk_migrator -d servicedesk_staging -f scripts/sql/lockdown_post_migrate.sql

BEGIN;

DO $$
BEGIN
    REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
    REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;
    REVOKE ALL ON ALL FUNCTIONS IN SCHEMA public FROM PUBLIC;

    REVOKE TRUNCATE, REFERENCES, TRIGGER ON ALL TABLES IN SCHEMA public FROM servicedesk_app;
    REVOKE UPDATE ON ALL SEQUENCES IN SCHEMA public FROM servicedesk_app;

    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM PUBLIC, servicedesk_app;
    END IF;
END
$$;

COMMIT;
