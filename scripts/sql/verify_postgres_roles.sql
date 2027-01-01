-- Verify PostgreSQL role attributes, ownership, default ACLs, and object privileges.
-- Run as servicedesk_migrator or PostgreSQL admin:
--   psql -v ON_ERROR_STOP=1 -U servicedesk_migrator -d servicedesk_staging -f scripts/sql/verify_postgres_roles.sql

\echo '=== 1. Role attributes ==='
SELECT
    rolname,
    rolcanlogin,
    rolsuper,
    rolcreatedb,
    rolcreaterole,
    rolinherit,
    rolreplication,
    rolbypassrls
FROM pg_roles
WHERE rolname IN ('servicedesk_migrator', 'servicedesk_app')
ORDER BY rolname;

\echo '=== 2. Role memberships (expected: 0 rows) ==='
SELECT r.rolname AS parent_role, m.rolname AS member_role
FROM pg_auth_members am
JOIN pg_roles r ON r.oid = am.roleid
JOIN pg_roles m ON m.oid = am.member
WHERE m.rolname IN ('servicedesk_migrator', 'servicedesk_app')
   OR r.rolname IN ('servicedesk_migrator', 'servicedesk_app')
ORDER BY parent_role, member_role;

\echo '=== 3. Database and public schema privileges ==='
SELECT
    current_database() AS database_name,
    pg_get_userbyid(n.nspowner) AS public_schema_owner,
    has_database_privilege('servicedesk_migrator', current_database(), 'CONNECT') AS migrator_db_connect,
    has_database_privilege('servicedesk_migrator', current_database(), 'TEMP') AS migrator_db_temp,
    has_schema_privilege('servicedesk_migrator', 'public', 'USAGE') AS migrator_schema_usage,
    has_schema_privilege('servicedesk_migrator', 'public', 'CREATE') AS migrator_schema_create,
    has_database_privilege('servicedesk_app', current_database(), 'CONNECT') AS app_db_connect,
    has_database_privilege('servicedesk_app', current_database(), 'CREATE') AS app_db_create,
    has_database_privilege('servicedesk_app', current_database(), 'TEMP') AS app_db_temp,
    has_schema_privilege('servicedesk_app', 'public', 'USAGE') AS app_schema_usage,
    has_schema_privilege('servicedesk_app', 'public', 'CREATE') AS app_schema_create
FROM pg_namespace n
WHERE n.nspname = 'public';

\echo '=== 4. Default privileges for servicedesk_migrator in schema public ==='
SELECT
    pg_get_userbyid(d.defaclrole) AS owner_role,
    n.nspname AS schema_name,
    d.defaclobjtype AS object_type,
    COALESCE(gr.rolname, 'PUBLIC') AS grantee,
    string_agg(a.privilege_type, ', ' ORDER BY a.privilege_type) AS privileges
FROM pg_default_acl d
JOIN pg_namespace n ON n.oid = d.defaclnamespace
CROSS JOIN LATERAL aclexplode(d.defaclacl) a
LEFT JOIN pg_roles gr ON gr.oid = a.grantee
WHERE n.nspname = 'public'
  AND pg_get_userbyid(d.defaclrole) = 'servicedesk_migrator'
GROUP BY pg_get_userbyid(d.defaclrole), n.nspname, d.defaclobjtype, gr.rolname
ORDER BY d.defaclobjtype, grantee;

\echo '=== 5. Object counts in schema public (if migrated) ==='
SELECT
    (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND c.relname <> '__EFMigrationsHistory') AS app_tables,
    (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname = 'public' AND c.relkind = 'S') AS sequences,
    (SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
     WHERE n.nspname = 'public') AS functions;

DO $$
DECLARE
    v_db_name text := current_database();
    v_role record;
    v_count integer;
    v_name text;
    v_public_owner text;
    v_tbl record;
    v_seq record;
    v_fn record;
BEGIN
    SELECT count(*) INTO v_count
    FROM pg_roles
    WHERE rolname IN ('servicedesk_migrator', 'servicedesk_app');
    IF v_count <> 2 THEN
        RAISE EXCEPTION 'Expected both servicedesk_migrator and servicedesk_app roles to exist (found %).', v_count;
    END IF;

    FOR v_role IN
        SELECT rolname, rolcanlogin, rolsuper, rolcreatedb, rolcreaterole, rolinherit, rolreplication, rolbypassrls
        FROM pg_roles
        WHERE rolname IN ('servicedesk_migrator', 'servicedesk_app')
    LOOP
        IF NOT v_role.rolcanlogin OR v_role.rolsuper OR v_role.rolcreatedb OR v_role.rolcreaterole
           OR v_role.rolinherit OR v_role.rolreplication OR v_role.rolbypassrls THEN
            RAISE EXCEPTION 'Role "%" has unexpected attributes: %', v_role.rolname, v_role;
        END IF;
    END LOOP;

    SELECT count(*) INTO v_count
    FROM pg_auth_members am
    JOIN pg_roles r ON r.oid = am.roleid
    JOIN pg_roles m ON m.oid = am.member
    WHERE m.rolname IN ('servicedesk_migrator', 'servicedesk_app')
       OR r.rolname IN ('servicedesk_migrator', 'servicedesk_app');
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'Unexpected role membership detected for servicedesk_migrator/servicedesk_app (count=%).', v_count;
    END IF;

    -- Database privileges
    IF NOT has_database_privilege('servicedesk_migrator', v_db_name, 'CONNECT')
       OR NOT has_database_privilege('servicedesk_migrator', v_db_name, 'TEMP') THEN
        RAISE EXCEPTION 'servicedesk_migrator must have CONNECT and TEMP on database "%".', v_db_name;
    END IF;

    IF NOT has_database_privilege('servicedesk_app', v_db_name, 'CONNECT') THEN
        RAISE EXCEPTION 'servicedesk_app must have CONNECT on database "%".', v_db_name;
    END IF;
    IF has_database_privilege('servicedesk_app', v_db_name, 'CREATE')
       OR has_database_privilege('servicedesk_app', v_db_name, 'TEMP') THEN
        RAISE EXCEPTION 'servicedesk_app must NOT have CREATE or TEMP on database "%".', v_db_name;
    END IF;

    SELECT count(*) INTO v_count
    FROM pg_database d
    CROSS JOIN LATERAL aclexplode(COALESCE(d.datacl, ARRAY[]::aclitem[])) a
    WHERE d.datname = v_db_name AND a.grantee = 0;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'PUBLIC must not hold direct privileges on database "%".', v_db_name;
    END IF;

    -- Schema public ownership and privileges
    SELECT pg_get_userbyid(n.nspowner) INTO v_public_owner
    FROM pg_namespace n
    WHERE n.nspname = 'public';
    IF v_public_owner <> 'servicedesk_migrator' THEN
        RAISE EXCEPTION 'Schema public owner must be servicedesk_migrator (actual: %).', v_public_owner;
    END IF;

    IF NOT has_schema_privilege('servicedesk_migrator', 'public', 'USAGE')
       OR NOT has_schema_privilege('servicedesk_migrator', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'servicedesk_migrator must have USAGE and CREATE on schema public.';
    END IF;

    IF NOT has_schema_privilege('servicedesk_app', 'public', 'USAGE')
       OR has_schema_privilege('servicedesk_app', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'servicedesk_app must have USAGE and must NOT have CREATE on schema public.';
    END IF;

    SELECT count(*) INTO v_count
    FROM pg_namespace n
    CROSS JOIN LATERAL aclexplode(COALESCE(n.nspacl, ARRAY[]::aclitem[])) a
    WHERE n.nspname = 'public' AND a.grantee = 0;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'PUBLIC must not hold privileges on schema public.';
    END IF;

    -- Default ACL checks for servicedesk_migrator in schema public
    SELECT count(*) INTO v_count
    FROM pg_default_acl d
    JOIN pg_namespace n ON n.oid = d.defaclnamespace
    CROSS JOIN LATERAL aclexplode(d.defaclacl) a
    WHERE n.nspname = 'public'
      AND pg_get_userbyid(d.defaclrole) = 'servicedesk_migrator'
      AND a.grantee = 0;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'PUBLIC must not hold default privileges for servicedesk_migrator in schema public.';
    END IF;

    SELECT count(DISTINCT a.privilege_type) INTO v_count
    FROM pg_default_acl d
    JOIN pg_namespace n ON n.oid = d.defaclnamespace
    CROSS JOIN LATERAL aclexplode(d.defaclacl) a
    JOIN pg_roles gr ON gr.oid = a.grantee
    WHERE n.nspname = 'public'
      AND pg_get_userbyid(d.defaclrole) = 'servicedesk_migrator'
      AND d.defaclobjtype = 'r'
      AND gr.rolname = 'servicedesk_app'
      AND a.privilege_type IN ('SELECT', 'INSERT', 'UPDATE', 'DELETE');
    IF v_count <> 4 THEN
        RAISE EXCEPTION 'Default table privileges for servicedesk_app must include SELECT, INSERT, UPDATE, DELETE.';
    END IF;

    SELECT count(DISTINCT a.privilege_type) INTO v_count
    FROM pg_default_acl d
    JOIN pg_namespace n ON n.oid = d.defaclnamespace
    CROSS JOIN LATERAL aclexplode(d.defaclacl) a
    JOIN pg_roles gr ON gr.oid = a.grantee
    WHERE n.nspname = 'public'
      AND pg_get_userbyid(d.defaclrole) = 'servicedesk_migrator'
      AND d.defaclobjtype = 'S'
      AND gr.rolname = 'servicedesk_app'
      AND a.privilege_type IN ('USAGE', 'SELECT');
    IF v_count <> 2 THEN
        RAISE EXCEPTION 'Default sequence privileges for servicedesk_app must include USAGE and SELECT.';
    END IF;

    SELECT count(DISTINCT a.privilege_type) INTO v_count
    FROM pg_default_acl d
    JOIN pg_namespace n ON n.oid = d.defaclnamespace
    CROSS JOIN LATERAL aclexplode(d.defaclacl) a
    JOIN pg_roles gr ON gr.oid = a.grantee
    WHERE n.nspname = 'public'
      AND pg_get_userbyid(d.defaclrole) = 'servicedesk_migrator'
      AND d.defaclobjtype = 'f'
      AND gr.rolname = 'servicedesk_app'
      AND a.privilege_type = 'EXECUTE';
    IF v_count <> 1 THEN
        RAISE EXCEPTION 'Default function privileges for servicedesk_app must include EXECUTE.';
    END IF;

    -- Post-migration object ownership & privilege assertions
    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        SELECT count(*) INTO v_count
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND c.relname <> '__EFMigrationsHistory';
        IF v_count < 32 THEN
            RAISE EXCEPTION 'Expected at least 32 application tables in public after migrate, found %.', v_count;
        END IF;

        FOREACH v_name IN ARRAY ARRAY[
            'user_profiles', 'category_routing_rules', 'notifications', 'notification_email_outbox',
            'article_votes', 'revoked_access_tokens', 'mfa_login_challenges', 'security_audit_logs',
            'email_verification_codes'
        ] LOOP
            IF to_regclass(format('public.%I', v_name)) IS NULL THEN
                RAISE EXCEPTION 'Required application table public.% is missing.', v_name;
            END IF;
        END LOOP;

        SELECT count(*) INTO v_count
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public' AND c.relkind = 'S';
        IF v_count < 3 THEN
            RAISE EXCEPTION 'Expected at least 3 sequences in public after migrate, found %.', v_count;
        END IF;

        SELECT count(*) INTO v_count
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND NOT EXISTS (
        SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.classid = 'pg_proc'::regclass AND d.deptype = 'e'
          );
        IF v_count < 2 THEN
            RAISE EXCEPTION 'Expected at least 2 application functions in public after migrate, found %.', v_count;
        END IF;

        IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector') THEN
            RAISE EXCEPTION 'Expected pgvector extension (vector) to be installed.';
        END IF;

        -- All tables and sequences in public must be owned by servicedesk_migrator.
        SELECT count(*) INTO v_count
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public'
          AND c.relkind IN ('r', 'p', 'S', 'v', 'm')
          AND pg_get_userbyid(c.relowner) <> 'servicedesk_migrator';
        IF v_count <> 0 THEN
            RAISE EXCEPTION 'Found % tables/sequences/views in public not owned by servicedesk_migrator.', v_count;
        END IF;

        -- All application (non-extension) functions in public must be owned by servicedesk_migrator.
        SELECT count(*) INTO v_count
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND NOT EXISTS (
              SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.classid = 'pg_proc'::regclass AND d.deptype = 'e'
          )
          AND pg_get_userbyid(p.proowner) <> 'servicedesk_migrator';
        IF v_count <> 0 THEN
            RAISE EXCEPTION 'Found % functions in public not owned by servicedesk_migrator.', v_count;
        END IF;

        -- __EFMigrationsHistory must be inaccessible to servicedesk_app and PUBLIC.
        IF has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'SELECT')
           OR has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'INSERT')
           OR has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'UPDATE')
           OR has_table_privilege('servicedesk_app', 'public."__EFMigrationsHistory"', 'DELETE') THEN
            RAISE EXCEPTION 'servicedesk_app must NOT have privileges on public."__EFMigrationsHistory".';
        END IF;

        -- Every application table must grant CRUD only (no TRUNCATE/REFERENCES/TRIGGER).
        FOR v_tbl IN
            SELECT format('%I.%I', n.nspname, c.relname) AS fqname
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND c.relname <> '__EFMigrationsHistory'
        LOOP
            IF NOT (has_table_privilege('servicedesk_app', v_tbl.fqname, 'SELECT')
                    AND has_table_privilege('servicedesk_app', v_tbl.fqname, 'INSERT')
                    AND has_table_privilege('servicedesk_app', v_tbl.fqname, 'UPDATE')
                    AND has_table_privilege('servicedesk_app', v_tbl.fqname, 'DELETE')) THEN
                RAISE EXCEPTION 'servicedesk_app lacks CRUD privileges on table %.', v_tbl.fqname;
            END IF;

            IF has_table_privilege('servicedesk_app', v_tbl.fqname, 'TRUNCATE')
               OR has_table_privilege('servicedesk_app', v_tbl.fqname, 'REFERENCES')
               OR has_table_privilege('servicedesk_app', v_tbl.fqname, 'TRIGGER') THEN
                RAISE EXCEPTION 'servicedesk_app holds forbidden TRUNCATE/REFERENCES/TRIGGER privilege on table %.', v_tbl.fqname;
            END IF;
        END LOOP;

        -- Every sequence must grant USAGE + SELECT, and NOT UPDATE.
        FOR v_seq IN
            SELECT format('%I.%I', n.nspname, c.relname) AS fqname
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'S'
        LOOP
            IF NOT (has_sequence_privilege('servicedesk_app', v_seq.fqname, 'USAGE')
                    AND has_sequence_privilege('servicedesk_app', v_seq.fqname, 'SELECT')) THEN
                RAISE EXCEPTION 'servicedesk_app lacks USAGE/SELECT on sequence %.', v_seq.fqname;
            END IF;

            IF has_sequence_privilege('servicedesk_app', v_seq.fqname, 'UPDATE') THEN
                RAISE EXCEPTION 'servicedesk_app must NOT hold UPDATE on sequence %.', v_seq.fqname;
            END IF;
        END LOOP;

        -- Every function in public must grant EXECUTE to servicedesk_app.
        FOR v_fn IN
            SELECT p.oid, format('%I.%I(%s)', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid)) AS fqsig
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'public'
        LOOP
            IF NOT has_function_privilege('servicedesk_app', v_fn.oid, 'EXECUTE') THEN
                RAISE EXCEPTION 'servicedesk_app lacks EXECUTE on function %.', v_fn.fqsig;
            END IF;
        END LOOP;
    END IF;

    RAISE NOTICE 'ALL ROLE AND PRIVILEGE CHECKS PASSED (database=%, post_migrate=%).',
        v_db_name, (to_regclass('public."__EFMigrationsHistory"') IS NOT NULL);
END
$$;
