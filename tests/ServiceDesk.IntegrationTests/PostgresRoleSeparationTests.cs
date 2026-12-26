using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DotNet.Testcontainers.Containers;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Npgsql;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Crud;
using ServiceDesk.Platform;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.Worker;
using Testcontainers.PostgreSql;
using Xunit;

namespace ServiceDesk.IntegrationTests;

/// <summary>
/// Kiểm thử tích hợp xác minh tách biệt hoàn toàn giữa role migration (<c>servicedesk_migrator</c>)
/// và role runtime (<c>servicedesk_app</c>) bằng bộ script SQL chính thức của Backend trên PostgreSQL 17 + pgvector 0.8.1 thật.
/// </summary>
[Trait("Category", "Integration")]
public sealed class PostgresRoleSeparationTests
{
    private const string ContainerSqlDir = "/tmp/sql";
    private const string DatabaseName = "servicedesk_staging";
    private const string AdminUser = "servicedesk";

    [Fact]
    public async Task OfficialSqlScriptsAndMigrationFlow_EnforceRoleSeparationAcrossApiAndWorker()
    {
        var sqlDir = Path.Combine(AppContext.BaseDirectory, "scripts", "sql");
        Directory.Exists(sqlDir).Should().BeTrue($"thư mục SQL '{sqlDir}' phải có mặt trong build output test");

        await using var postgres = new PostgreSqlBuilder(TestPostgresImages.PgVector17)
            .WithDatabase(DatabaseName)
            .WithUsername(AdminUser)
            .WithPassword("Admin!Boot#2026")
            .WithResourceMapping(new DirectoryInfo(sqlDir), ContainerSqlDir)
            .Build();

        await postgres.StartAsync();

        var adminConnectionString = postgres.GetConnectionString();
        const string adminPassword = "Admin!Boot#2026";
        var migratorPassword = $"Mig!{Guid.NewGuid():N}+a='b";
        var appPassword = $"App!{Guid.NewGuid():N}+c='d";

        // 0. Xác nhận PostgreSQL >= 17 và pgvector 0.8.1 sẵn sàng
        await AssertPg17AndVectorAvailableAsync(adminConnectionString);

        // 1. Negative check: provision_postgres_roles.sql thiếu biến -v phải dừng với exit code != 0
        var missingVarProvision = await ExecPsqlFileAsync(
            postgres,
            AdminUser,
            adminPassword,
            "provision_postgres_roles.sql");
        missingVarProvision.ExitCode.Should().NotBe(0);
        (missingVarProvision.Stdout + missingVarProvision.Stderr).Should().Contain("missing required psql variable");

        // 2. Negative check: verify_postgres_roles.sql trước khi provision phải thất bại
        var preProvisionVerify = await ExecPsqlFileAsync(
            postgres,
            AdminUser,
            adminPassword,
            "verify_postgres_roles.sql");
        preProvisionVerify.ExitCode.Should().NotBe(0);

        // 3. Provision bằng PostgreSQL admin với mật khẩu ngẫu nhiên chứa ký tự đặc biệt (', +, =) và không lộ mật khẩu ra log
        var provisionResult = await ExecPsqlFileAsync(
            postgres,
            AdminUser,
            adminPassword,
            "provision_postgres_roles.sql",
            ("migrator_password", migratorPassword),
            ("app_password", appPassword));
        AssertPsqlSuccess(provisionResult, "provision_postgres_roles.sql (lần 1)");
        (provisionResult.Stdout + provisionResult.Stderr).Should().NotContain(migratorPassword);
        (provisionResult.Stdout + provisionResult.Stderr).Should().NotContain(appPassword);

        // 4. Pre-migration verify chạy bằng chính servicedesk_migrator qua TCP (SCRAM-SHA-256)
        var preMigrateVerify = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_migrator",
            migratorPassword,
            "verify_postgres_roles.sql");
        AssertPsqlSuccess(preMigrateVerify, "verify_postgres_roles.sql (pre-migrate)");
        (preMigrateVerify.Stdout + preMigrateVerify.Stderr).Should().Contain("post_migrate=f");

        var migratorConnectionString = WithCredentials(adminConnectionString, "servicedesk_migrator", migratorPassword);
        var appConnectionString = WithCredentials(adminConnectionString, "servicedesk_app", appPassword);

        // 5. Chỉ dùng servicedesk_migrator để chạy migrate, seed-roles và bootstrap-admin
        await RunMigratorMaintenanceAsync(
            migratorConnectionString,
            "admin-role-separation@example.com",
            "Admin!Pass#2026");

        // 6. Negative check: sau migrate và trước lockdown_post_migrate.sql, verify_postgres_roles.sql phải phát hiện quyền trên __EFMigrationsHistory
        var unlockedHistoryVerify = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_migrator",
            migratorPassword,
            "verify_postgres_roles.sql");
        unlockedHistoryVerify.ExitCode.Should().NotBe(0);
        (unlockedHistoryVerify.Stdout + unlockedHistoryVerify.Stderr).Should().Contain("__EFMigrationsHistory");

        // 7. Chạy lockdown_post_migrate.sql bằng servicedesk_migrator, rồi xác minh lại cả role matrix lẫn ranh giới runtime
        var lockdownResult = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_migrator",
            migratorPassword,
            "lockdown_post_migrate.sql");
        AssertPsqlSuccess(lockdownResult, "lockdown_post_migrate.sql (lần 1)");

        var postMigrateVerify = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_migrator",
            migratorPassword,
            "verify_postgres_roles.sql");
        AssertPsqlSuccess(postMigrateVerify, "verify_postgres_roles.sql (post-migrate)");
        (postMigrateVerify.Stdout + postMigrateVerify.Stderr).Should().Contain("post_migrate=t");
        await AssertExtensionFunctionPrivilegesAsync(adminConnectionString);

        var boundaryVerify = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_app",
            appPassword,
            "verify_app_runtime_boundaries.sql");
        AssertPsqlSuccess(boundaryVerify, "verify_app_runtime_boundaries.sql (lần 1)");
        (boundaryVerify.Stdout + boundaryVerify.Stderr).Should().Contain("ALL RUNTIME BOUNDARY CHECKS PASSED");

        // 8. Kiểm tra idempotency: chạy lại provision + migrate + seed-roles + lockdown + cả 2 bước verify
        var secondProvision = await ExecPsqlFileAsync(
            postgres,
            AdminUser,
            adminPassword,
            "provision_postgres_roles.sql",
            ("migrator_password", migratorPassword),
            ("app_password", appPassword));
        AssertPsqlSuccess(secondProvision, "provision_postgres_roles.sql (lần 2)");

        await RunMigratorMaintenanceAsync(migratorConnectionString, adminEmail: null, adminPassword: null);

        var secondLockdown = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_migrator",
            migratorPassword,
            "lockdown_post_migrate.sql");
        AssertPsqlSuccess(secondLockdown, "lockdown_post_migrate.sql (lần 2)");

        var secondVerify = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_migrator",
            migratorPassword,
            "verify_postgres_roles.sql");
        AssertPsqlSuccess(secondVerify, "verify_postgres_roles.sql (lần 2)");

        var secondBoundaryVerify = await ExecPsqlFileAsync(
            postgres,
            "servicedesk_app",
            appPassword,
            "verify_app_runtime_boundaries.sql");
        AssertPsqlSuccess(secondBoundaryVerify, "verify_app_runtime_boundaries.sql (lần 2)");

        // 9. API runtime chỉ dùng servicedesk_app: /health/ready, register, login, refresh, tạo ticket (next_ticket_number) và bình luận
        await using (var apiFactory = new RoleSeparatedApiFactory(appConnectionString))
        {
            using var client = apiFactory.CreateClient();

            using var readyResponse = await client.GetAsync("/health/ready");
            readyResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            var userEmail = $"requester-{Guid.NewGuid():N}@example.com";
            const string userPassword = "Requester!Pass#2026";

            using var registerResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest
            {
                Email = userEmail,
                Password = userPassword,
                FullName = "Role Separation Requester"
            });
            registerResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            var registered = await registerResponse.Content.ReadFromJsonAsync<AuthPayload>();
            registered.Should().NotBeNull();
            registered!.Token.Should().NotBeNullOrWhiteSpace();

            using var loginResponse = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
            {
                Email = userEmail,
                Password = userPassword
            });
            loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var loggedIn = await loginResponse.Content.ReadFromJsonAsync<AuthPayload>();
            loggedIn.Should().NotBeNull();
            loggedIn!.Token.Should().NotBeNullOrWhiteSpace();
            loggedIn.RefreshToken.Should().NotBeNullOrWhiteSpace();

            using var refreshResponse = await client.PostAsJsonAsync(
                "/api/auth/refresh",
                new RefreshAuthRequest(loggedIn.RefreshToken!));
            refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var refreshed = await refreshResponse.Content.ReadFromJsonAsync<AuthPayload>();
            refreshed.Should().NotBeNull();
            refreshed!.Token.Should().NotBeNullOrWhiteSpace();

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.Token);

            using var createTicketResponse = await client.PostAsJsonAsync(
                "/api/tickets",
                new CreateTicketCommand(
                    Title: "VPN mất kết nối sau nâng cấp PG17",
                    Description: "Kiểm tra luồng ghi ticket và hàm sinh mã tuần tự dưới quyền servicedesk_app.",
                    CategoryId: "NET"));
            createTicketResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            var ticket = await createTicketResponse.Content.ReadFromJsonAsync<TicketDto>();
            ticket.Should().NotBeNull();
            ticket!.TicketNumber.Should().NotBeNullOrWhiteSpace();

            using var commentResponse = await client.PostAsJsonAsync(
                $"/api/tickets/{ticket.Id}/comments",
                new { content = "Đã xác nhận phản hồi bình luận dưới role runtime." });
            commentResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        // 10. Worker runtime chỉ dùng servicedesk_app: SLA sweep, reconciliation sweep và truy vấn queue đặt lại mật khẩu
        await VerifyWorkerUnderAppRoleAsync(appConnectionString);

        // 11. Negative checks trực tiếp qua Npgsql dưới servicedesk_app: chặn DDL, TEMP TABLE, TRUNCATE và __EFMigrationsHistory
        await AssertAppRoleCannotRunDdlOrTouchEfHistoryAsync(appConnectionString);
    }

    private static async Task AssertExtensionFunctionPrivilegesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT
                has_function_privilege('servicedesk_migrator', 'public.unaccent(text)', 'EXECUTE'),
                has_function_privilege('servicedesk_app', 'public.unaccent(text)', 'EXECUTE'),
                NOT EXISTS (
                    SELECT 1
                    FROM pg_proc AS p
                    JOIN pg_namespace AS n ON n.oid = p.pronamespace
                    CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) AS acl
                    WHERE n.nspname = 'public'
                    AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.classid = 'pg_proc'::regclass AND d.deptype = 'e')
                      AND acl.grantee = 0
                      AND acl.privilege_type = 'EXECUTE')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0), "servicedesk_migrator must retain EXECUTE on the extension-owned unaccent function");
        Assert.True(reader.GetBoolean(1), "servicedesk_app must retain EXECUTE required by verify_postgres_roles.sql");
        Assert.True(reader.GetBoolean(2), "PUBLIC must not retain EXECUTE on non-extension functions in public");
    }

    private static async Task AssertPg17AndVectorAvailableAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        await using var versionCmd = new NpgsqlCommand("SELECT current_setting('server_version_num')::int;", conn);
        var versionNum = (int)(await versionCmd.ExecuteScalarAsync())!;
        versionNum.Should().BeGreaterThanOrEqualTo(170000);

        await using var vectorCmd = new NpgsqlCommand(
            "SELECT default_version FROM pg_available_extensions WHERE name = 'vector';", conn);
        var vectorVersion = (string?)await vectorCmd.ExecuteScalarAsync();
        vectorVersion.Should().NotBeNull();
        vectorVersion!.Should().StartWith("0.8.1");
    }

    private static Task<ExecResult> ExecPsqlFileAsync(
        PostgreSqlContainer postgres,
        string username,
        string password,
        string fileName,
        params (string Name, string Value)[] variables)
    {
        var command = new List<string>
        {
            "env",
            $"PGPASSWORD={password}",
            "psql",
            "-v",
            "ON_ERROR_STOP=1"
        };

        foreach (var (name, value) in variables)
        {
            command.Add("-v");
            command.Add($"{name}={value}");
        }

        command.Add("-h");
        command.Add("127.0.0.1");
        command.Add("-U");
        command.Add(username);
        command.Add("-d");
        command.Add(DatabaseName);
        command.Add("-f");
        command.Add($"{ContainerSqlDir}/{fileName}");

        return postgres.ExecAsync(command);
    }

    private static void AssertPsqlSuccess(ExecResult result, string stepName)
    {
        result.ExitCode.Should().Be(
            0,
            $"bước '{stepName}' thất bại (exit={result.ExitCode}). Stdout: {result.Stdout}\nStderr: {result.Stderr}");
    }

    private static async Task RunMigratorMaintenanceAsync(
        string migratorConnectionString,
        string? adminEmail,
        string? adminPassword)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = migratorConnectionString
        });
        builder.Services.AddInfrastructure(builder.Configuration).AddIdentityStores();
        builder.Services.AddScoped<DatabaseMaintenance>();

        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var maintenance = scope.ServiceProvider.GetRequiredService<DatabaseMaintenance>();

        await maintenance.MigrateAsync();
        await maintenance.SeedRolesAsync();
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
        {
            await maintenance.BootstrapAdminAsync(adminEmail, adminPassword);
        }
    }

    private static async Task VerifyWorkerUnderAppRoleAsync(string appConnectionString)
    {
        var storageMock = CreateStubStorage();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = "Development"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = appConnectionString,
            ["Attachments:OrphanRetentionHours"] = "24",
            ["Otp:Key"] = OtpTestSettings.Key
        });
        builder.Services.AddWorkerServices(builder.Configuration);
        builder.Services.RemoveAll<IObjectStorageService>();
        builder.Services.AddSingleton(storageMock.Object);

        using var host = builder.Build();

        var hostedServices = host.Services.GetServices<IHostedService>().ToList();
        var slaWorker = hostedServices.OfType<SlaEvaluationWorker>().Single();
        var attachmentWorker = hostedServices.OfType<AttachmentReconciliationWorker>().Single();

        var slaResult = await slaWorker.RunEvaluationSweepAsync(CancellationToken.None);
        slaResult.FailedCount.Should().Be(0);

        var reconciliationResult = await attachmentWorker.RunSweepAsync(CancellationToken.None);
        reconciliationResult.Should().NotBeNull();
        attachmentWorker.Status.Should().BeOneOf("NoWork", "Success");

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var jobsCount = await db.Database
            .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM public.password_reset_jobs")
            .SingleAsync();
        jobsCount.Should().BeGreaterThanOrEqualTo(0);
    }

    private static async Task AssertAppRoleCannotRunDdlOrTouchEfHistoryAsync(string appConnectionString)
    {
        await using var conn = new NpgsqlConnection(appConnectionString);
        await conn.OpenAsync();

        var forbiddenStatements = new[]
        {
            "CREATE TABLE public._ddl_denied_probe (id int);",
            "CREATE TEMP TABLE _temp_denied_probe (id int);",
            "ALTER TABLE public.tickets ADD COLUMN _ddl_denied int;",
            "DROP TABLE public.tickets;",
            "TRUNCATE TABLE public.tickets;",
            "CREATE FUNCTION public._fn_denied() RETURNS int LANGUAGE SQL AS 'SELECT 1';",
            "SELECT COUNT(*) FROM public.\"__EFMigrationsHistory\";",
            "INSERT INTO public.\"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('20990101000000_Probe', '10.0.0');"
        };

        foreach (var statement in forbiddenStatements)
        {
            await using var cmd = new NpgsqlCommand(statement, conn);
            var act = () => cmd.ExecuteScalarAsync();
            var error = await act.Should().ThrowAsync<PostgresException>(
                $"servicedesk_app phải bị từ chối thực thi: {statement}");
            error.Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    private static string WithCredentials(string baseConnectionString, string username, string password)
    {
        var builder = new NpgsqlConnectionStringBuilder(baseConnectionString)
        {
            Username = username,
            Password = password,
            Pooling = false
        };
        return builder.ConnectionString;
    }

    private static Mock<IObjectStorageService> CreateStubStorage()
    {
        var storage = new Mock<IObjectStorageService>();
        storage.SetupGet(s => s.DefaultBucket).Returns("servicedesk-test");
        storage.SetupGet(s => s.UploadExpirySeconds).Returns(900);
        storage.SetupGet(s => s.DownloadExpirySeconds).Returns(300);
        storage.Setup(s => s.ListAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageObjectPage([], null));
        storage.Setup(s => s.StatAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((StoredObject?)null);
        return storage;
    }

    private sealed class RoleSeparatedApiFactory(string appConnectionString) : WebApplicationFactory<ServiceDesk.Api.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:ConnectionString"] = appConnectionString,
                    ["Auth:RequireEmailVerification"] = "false",
                    ["Auth:Registration:Enabled"] = "true"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddTestOtpKey();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(appConnectionString));

                services.RemoveAll<IObjectStorageService>();
                services.AddSingleton(CreateStubStorage().Object);
            });
        }
    }

    private sealed record AuthPayload(string? Token, string? RefreshToken);
}
