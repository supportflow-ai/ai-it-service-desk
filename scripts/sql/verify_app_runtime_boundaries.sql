-- Runtime boundary and negative DDL verification executed directly as servicedesk_app.
-- Safe to run on Staging after `migrate`, `lockdown_post_migrate.sql`, and `seed-roles` (leaves no data changes).
--   psql -v ON_ERROR_STOP=1 -U servicedesk_app -d servicedesk_staging -f scripts/sql/verify_app_runtime_boundaries.sql

BEGIN;

DO $$
DECLARE
    v_triage_count integer;
    v_role_count integer;
BEGIN
    IF current_user <> 'servicedesk_app' THEN
        RAISE EXCEPTION 'This verification script must be executed as servicedesk_app (current_user=%).', current_user;
    END IF;

    -- 1. Positive runtime checks (advisory locks + reading seeded core tables)
    SET LOCAL lock_timeout = '5s';
    PERFORM pg_advisory_xact_lock(hashtextextended('servicedesk:staging-verify', 0));

    SELECT count(*) INTO v_triage_count
    FROM public.support_teams
    WHERE code = 'MANUAL_TRIAGE' AND is_triage_queue = TRUE;
    IF v_triage_count <> 1 THEN
        RAISE EXCEPTION 'Expected MANUAL_TRIAGE support team row (count=%).', v_triage_count;
    END IF;

    SELECT count(*) INTO v_role_count
    FROM public."AspNetRoles"
    WHERE "Name" IN ('Requester', 'Agent', 'Admin');
    IF v_role_count < 3 THEN
        RAISE EXCEPTION 'Expected 3 seeded Identity roles (Requester, Agent, Admin), found %.', v_role_count;
    END IF;

    -- Positive pgvector check (cosine distance operator) under servicedesk_app
    PERFORM '[1,0,0]'::vector <=> '[1,0,0]'::vector;

    -- 2. Negative boundary checks: every forbidden DDL/admin operation must fail with SQLSTATE 42501.
    BEGIN
        CREATE TABLE public._staging_ddl_probe (id int);
        RAISE EXCEPTION 'SECURITY FAILURE: servicedesk_app was allowed to CREATE TABLE in public.';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    BEGIN
        CREATE TEMP TABLE _staging_temp_probe (id int);
        RAISE EXCEPTION 'SECURITY FAILURE: servicedesk_app was allowed to CREATE TEMP TABLE.';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    BEGIN
        ALTER TABLE public.tickets ADD COLUMN _staging_probe int;
        RAISE EXCEPTION 'SECURITY FAILURE: servicedesk_app was allowed to ALTER TABLE public.tickets.';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    BEGIN
        DROP TABLE public.tickets;
        RAISE EXCEPTION 'SECURITY FAILURE: servicedesk_app was allowed to DROP TABLE public.tickets.';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    BEGIN
        TRUNCATE TABLE public.tickets;
        RAISE EXCEPTION 'SECURITY FAILURE: servicedesk_app was allowed to TRUNCATE TABLE public.tickets.';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    BEGIN
        PERFORM 1 FROM public."__EFMigrationsHistory" LIMIT 1;
        RAISE EXCEPTION 'SECURITY FAILURE: servicedesk_app was allowed to SELECT from public."__EFMigrationsHistory".';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    RAISE NOTICE 'ALL RUNTIME BOUNDARY CHECKS PASSED FOR servicedesk_app (triage_rows=%, identity_roles=%).',
        v_triage_count, v_role_count;
END
$$;

ROLLBACK;
