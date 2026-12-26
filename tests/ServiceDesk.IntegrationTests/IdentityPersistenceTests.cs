using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using ServiceDesk.Platform.Persistence;
using Xunit;
namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class IdentityPersistenceTests(ServiceDeskWebApplicationFactory factory) : IClassFixture<ServiceDeskWebApplicationFactory>
{
    [Fact]
    public async Task RegistrationUniqueViolationRaceReturnsDuplicateEmailFailure()
    {
        var email = $"regdup-{Guid.NewGuid():N}@test.invalid";
        var suffix = Guid.NewGuid().ToString("N");
        var functionName = $"test_regdup_{suffix}";
        var triggerName = $"test_regdup_trigger_{suffix}";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceDesk.Platform.Persistence.ApplicationDbContext>();
            // Identifiers are generated from Guid hex only; PostgreSQL does not permit parameters for DDL identifiers.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"""
                CREATE FUNCTION public.{functionName}() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF NEW."NormalizedEmail" = '{email.ToUpperInvariant()}' THEN
                    RAISE EXCEPTION USING ERRCODE = '23505', CONSTRAINT = 'UserNameIndex', MESSAGE = 'simulated concurrent duplicate registration';
                    END IF;
                    RETURN NEW;
                END
                $fn$;
                """);
            await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER {triggerName} BEFORE INSERT ON public.\"AspNetUsers\" FOR EACH ROW EXECUTE FUNCTION public.{functionName}();");
#pragma warning restore EF1002
        }

        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>()
                .CreateRequesterAsync(email, "Test@1234", null, default);
            Assert.Null(result.User);
            Assert.Contains(result.Errors, error => error.Contains("already registered", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await using var cleanup = factory.Services.CreateAsyncScope();
            var db = cleanup.ServiceProvider.GetRequiredService<ServiceDesk.Platform.Persistence.ApplicationDbContext>();
            // Same generated identifiers as above.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS {triggerName} ON public.\"AspNetUsers\"; DROP FUNCTION IF EXISTS public.{functionName}();");
#pragma warning restore EF1002
        }
    }

    [Fact]
    public async Task LockoutIsPersistedAcrossScopes_ExpiresAndSuccessfulLoginResetsFailures()
    {
        var email = $"lockout-{Guid.NewGuid()}@test.invalid";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var gateway = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
            Assert.NotNull((await gateway.CreateRequesterAsync(email, "Test@1234", null, default)).User);
        }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>().SignInAsync(email, "wrong", DateTime.UtcNow, default));
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            Assert.True(await users.IsLockedOutAsync(user));
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>().SignInAsync(email, "Test@1234", DateTime.UtcNow, default));
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(-1));
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var gateway = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
            Assert.NotNull(await gateway.SignInAsync(email, "Test@1234", DateTime.UtcNow, default));
            Assert.Null(await gateway.SignInAsync(email, "wrong", DateTime.UtcNow, default));
            Assert.NotNull(await gateway.SignInAsync(email, "Test@1234", DateTime.UtcNow, default));
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            Assert.Equal(0, (await users.FindByEmailAsync(email))!.AccessFailedCount);
        }
    }

    [Fact]
    public async Task FullNameClaimPersistsAndIsReturnedByFreshGateway()
    {
        var email = $"fullname-{Guid.NewGuid()}@test.invalid";
        string userId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>()
                .CreateRequesterAsync(email, "Test@1234", "  Example User  ", default);
            userId = result.User!.UserId;
            Assert.Equal("Example User", result.User.FullName);
        }

        await using var freshScope = factory.Services.CreateAsyncScope();
        var user = await freshScope.ServiceProvider.GetRequiredService<IUserProfileGateway>()
            .FindByIdAsync(userId, default);
        Assert.Equal("Example User", user!.FullName);
    }

    [Fact]
    public async Task UserDirectoryReturnsDepartmentAndNullForMissingProfile()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var account = await scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>()
            .CreateRequesterAsync($"department-{Guid.NewGuid()}@test.invalid", "Test@1234", null, default);
        var userId = Guid.Parse(account.User!.UserId);
        var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        Assert.Null(await directory.FindDepartmentIdAsync(userId));

        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var department = Department.Create($"IT-{Guid.NewGuid():N}", "IT", null, DateTime.UtcNow);
        context.Departments.Add(department);
        context.UserProfiles.Add(UserProfile.Create(userId.ToString(), department.Id, DateTime.UtcNow));
        await context.SaveChangesAsync();

        Assert.Equal(department.Id, await directory.FindDepartmentIdAsync(userId));
    }

    [Fact]
    public async Task AdminGatewayCreatesUserAndPersistsDepartmentProfile()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roles.RoleExistsAsync(RoleNames.Requester)) await roles.CreateAsync(new IdentityRole(RoleNames.Requester));
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var department = Department.Create($"IT-{Guid.NewGuid():N}", "IT", null, DateTime.UtcNow);
        context.Departments.Add(department);
        await context.SaveChangesAsync();

        var email = $"admin-create-{Guid.NewGuid()}@test.invalid";
        var result = await scope.ServiceProvider.GetRequiredService<IUserAdminGateway>().CreateAdminUserAsync(
            email, "Test@1234", "New User", null, [RoleNames.Requester], department.Id, true, DateTime.UtcNow, default);

        Assert.NotNull(result.User);
        Assert.Equal(department.Id, result.User.DepartmentId);
        Assert.Equal("IT", result.User.DepartmentName);
        Assert.True(await context.UserProfiles.AnyAsync(profile => profile.UserId == result.User.UserId && profile.DepartmentId == department.Id));
    }

    [Fact]
    public async Task UpdateDepartmentUpsertsProfileIdempotently()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
        var user = (await accounts.CreateRequesterAsync($"profile-upsert-{Guid.NewGuid():N}@test.invalid", "Test@1234", null, default)).User!;
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var department = Department.Create($"D-{Guid.NewGuid():N}", "IT", null, DateTime.UtcNow);
        context.Departments.Add(department);
        await context.SaveChangesAsync();

        var gateway = scope.ServiceProvider.GetRequiredService<IUserProfileGateway>();
        var firstUpdate = new DateTime(2026, 12, 22, 4, 59, 0, DateTimeKind.Utc);
        var secondUpdate = new DateTime(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc);
        Assert.True(await gateway.UpdateDepartmentAsync(user.UserId, department.Id, firstUpdate, default));
        Assert.True(await gateway.UpdateDepartmentAsync(user.UserId, department.Id, secondUpdate, default));

        var profiles = await context.UserProfiles.AsNoTracking().Where(profile => profile.UserId == user.UserId).ToListAsync();
        var profile = Assert.Single(profiles);
        Assert.Equal(department.Id, profile.DepartmentId);
        Assert.Equal(secondUpdate, profile.UpdatedAt);
        Assert.False(await gateway.UpdateDepartmentAsync(user.UserId, Guid.NewGuid(), DateTime.UtcNow, default));
    }

    [Fact]
    public async Task AdminListLeftJoinsUsersWithoutProfilesAndFiltersByDepartment()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
        var prefix = $"admin-list-{Guid.NewGuid():N}";
        var withoutProfile = (await accounts.CreateRequesterAsync($"{prefix}-none@test.invalid", "Test@1234", null, default)).User!;
        var withProfile = (await accounts.CreateRequesterAsync($"{prefix}-dept@test.invalid", "Test@1234", null, default)).User!;
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var department = Department.Create($"D-{Guid.NewGuid():N}", "Support", null, DateTime.UtcNow);
        context.Departments.Add(department);
        await context.SaveChangesAsync();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IUserProfileGateway>()
            .UpdateDepartmentAsync(withProfile.UserId, department.Id, DateTime.UtcNow, default));

        var gateway = scope.ServiceProvider.GetRequiredService<IUserAdminGateway>();
        var all = await gateway.ListAdminUsersAsync(1, 20, null, default, prefix);
        Assert.Equal(2, all.TotalCount);
        Assert.Null(Assert.Single(all.Items, item => item.UserId == withoutProfile.UserId).DepartmentId);
        Assert.Equal(department.Id, Assert.Single(all.Items, item => item.UserId == withProfile.UserId).DepartmentId);

        var filtered = await gateway.ListAdminUsersAsync(1, 20, null, default, prefix, department.Id);
        Assert.Equal(1, filtered.TotalCount);
        Assert.Equal(withProfile.UserId, Assert.Single(filtered.Items).UserId);
    }

    [Fact]
    public async Task RoleWriteFailureRollsBackUserCreation()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var email = $"rollback-{Guid.NewGuid()}@test.invalid";
        await context.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION fail_test_role_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'synthetic role write failure'; END $$;
            CREATE TRIGGER fail_role_write BEFORE INSERT ON "AspNetUserRoles"
                FOR EACH ROW EXECUTE FUNCTION fail_test_role_write();
            """);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>()
                .CreateRequesterAsync(email, "Test@1234", null, default));
            context.ChangeTracker.Clear();
            Assert.False(await context.Users.AnyAsync(u => u.Email == email));
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_role_write ON \"AspNetUserRoles\"; DROP FUNCTION fail_test_role_write();");
        }
    }
}
