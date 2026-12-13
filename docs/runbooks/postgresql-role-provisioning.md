# PostgreSQL role provisioning and runtime boundary

## Scope

This runbook defines the PostgreSQL login roles used by the release Compose stack:

- \`servicedesk_migrator\`: owns schema \`public\`, runs EF Core migrations and the explicitly approved Migrator maintenance commands.
- \`servicedesk_app\`: runtime identity shared by API replicas and Worker. It receives only application DML privileges; it must not own schema objects or modify EF migration history.
- \`servicedesk\`: initial PostgreSQL container administrator from \`POSTGRES_USER\`; use only for initial role provisioning and cluster/database administration. Never use it in API or Worker connection strings.

The scripts target PostgreSQL 17, database \`servicedesk\`, and schema \`public\`, matching \`deploy/compose.release.yml\` in the Infra repository. Review these assumptions before adapting the scripts to another database name or schema.

## Credential handling

The provisioning script prompts for both passwords without echoing them. Do not put passwords in Git, command history, CI logs, workflow inputs, or this document. Supply the resulting values only through the protected deployment environment/secret store:

- \`MIGRATOR_DATABASE_CONNECTION_STRING\` → \`servicedesk_migrator\`
- \`APP_DATABASE_CONNECTION_STRING\` → \`servicedesk_app\`

The database administrator password is separate and must not be reused as either application credential. Rotate credentials through the approved secret-management process.

## Initial provisioning

Only run against a newly initialized, explicitly identified PostgreSQL database. Confirm the Docker context, Compose project, service, host, port and database name from the deployment record. Verify the target is the intended Staging database before any write. Take a backup first if the database is not disposable.

From the Backend repository root, execute as the initial database administrator:

\`\`\`bash
psql -X -v ON_ERROR_STOP=1 -U servicedesk -d servicedesk \\
  -f scripts/sql/provision_postgres_roles.sql
\`\`\`

The script creates or updates the two login roles with least-privilege role attributes, removes implicit PUBLIC database/schema/table/sequence/function grants, assigns schema ownership to the migrator, and grants the application role database CONNECT, schema USAGE, table SELECT/INSERT/UPDATE/DELETE, sequence USAGE/SELECT and function EXECUTE. It also sets default privileges for future objects created by the migrator.

The application role receives no database CREATE/TEMP, schema CREATE, table TRUNCATE/REFERENCES/TRIGGER, or sequence UPDATE privileges.

## Migration and post-migration lockdown

1. Run the Backend Migrator \`migrate\` command with \`MIGRATOR_DATABASE_CONNECTION_STRING\`.
2. Apply the post-migration lockdown while connected as \`servicedesk_migrator\`:

   \`\`\`bash
   psql -X -v ON_ERROR_STOP=1 \\
     --dbname="$MIGRATOR_DATABASE_CONNECTION_STRING" \\
     -f scripts/sql/lockdown_post_migrate.sql
   \`\`\`

3. Run \`seed-roles\` and, only during approved first-time bootstrap, \`bootstrap-admin\` using the migrator connection. Do not use the app connection for either command.
4. Run the verification script as \`servicedesk_migrator\`:

   \`\`\`bash
   psql -X -v ON_ERROR_STOP=1 \\
     --dbname="$MIGRATOR_DATABASE_CONNECTION_STRING" \\
     -f scripts/sql/verify_postgres_roles.sql
   \`\`\`

5. Run the runtime boundary verification with the exact application connection string:

   \`\`\`bash
   psql -X -v ON_ERROR_STOP=1 \\
     --dbname="$APP_DATABASE_CONNECTION_STRING" \\
     -f scripts/sql/verify_app_runtime_boundaries.sql
   \`\`\`

Both verification commands must print their respective \`ALL ... CHECKS PASSED\` marker and exit zero. Any failure blocks API/Worker startup and gateway traffic. Do not suppress errors or continue after a failed check.

## Operational constraints

- Never execute these scripts against an unverified host, database, Docker context, or environment.
- Never run initial provisioning against a database containing application data without a reviewed change/backup plan.
- Do not pass passwords as command-line \`-v\` arguments; the provisioning script prompts silently.
- Do not run migrations as \`servicedesk\` or \`servicedesk_app\`.
- Do not grant the app role ownership, superuser, CREATEDB, CREATEROLE, BYPASSRLS, database CREATE/TEMP, schema CREATE, migration-history write access, or destructive DDL privileges.
- Re-run both verification scripts after any privilege, schema, ownership, or migration change.
- PostgreSQL grants are additive across role memberships and PUBLIC. Review memberships and inherited grants if a verification result differs from the expected boundary.
- The SQL assumes the database name is \`servicedesk\` and the schema is \`public\`; update the scripts and tests together if the deployment contract changes.

## Rollback

These scripts are additive/privilege-setting operations and do not drop databases, tables, application data, or login roles. If provisioning is interrupted, stop deployment and inspect role attributes, schema ownership and ACLs before retrying. Do not automatically drop roles or revoke ownership on a live database; use a reviewed corrective SQL change and a maintenance window.
