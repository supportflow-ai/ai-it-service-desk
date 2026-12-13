-- Apply after EF migrations, while connected as servicedesk_migrator.
-- Then run seed-roles/bootstrap-admin as servicedesk_migrator.
\set ON_ERROR_STOP on

DO $$
BEGIN
    IF current_user <> 'servicedesk_migrator' THEN
        RAISE EXCEPTION 'Must run as servicedesk_migrator; current_user=%', current_user;
    END IF;
    IF current_database() <> 'servicedesk' THEN
        RAISE EXCEPTION 'Unexpected database: %', current_database();
    END IF;
END
$$;

REVOKE ALL PRIVILEGES ON DATABASE servicedesk FROM PUBLIC;
GRANT CONNECT ON DATABASE servicedesk TO servicedesk_migrator, servicedesk_app;
REVOKE TEMPORARY, CREATE ON DATABASE servicedesk FROM servicedesk_app;

ALTER SCHEMA public OWNER TO servicedesk_migrator;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO servicedesk_migrator;
GRANT USAGE ON SCHEMA public TO servicedesk_app;
REVOKE CREATE ON SCHEMA public FROM servicedesk_app;

REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA public FROM PUBLIC;
REVOKE TRUNCATE, REFERENCES, TRIGGER ON ALL TABLES IN SCHEMA public FROM servicedesk_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO servicedesk_app;

REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;
REVOKE UPDATE ON ALL SEQUENCES IN SCHEMA public FROM servicedesk_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO servicedesk_app;

REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA public FROM PUBLIC;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO servicedesk_app;

-- The runtime identity must never be able to inspect or modify EF migration history.
REVOKE ALL PRIVILEGES ON TABLE public."__EFMigrationsHistory" FROM PUBLIC;
REVOKE ALL PRIVILEGES ON TABLE public."__EFMigrationsHistory" FROM servicedesk_app;

-- Enforce the same boundary for objects created by future migrations.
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

\echo 'Post-migration privilege lockdown applied.'
