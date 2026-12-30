using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ServiceDesk.Modules.Identity.Application.Contracts;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Domain;
using ServiceDesk.Modules.Identity.Infrastructure.Security;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class EnterpriseIdentityIntegrationTests(ServiceDeskWebApplicationFactory factory) : IClassFixture<ServiceDeskWebApplicationFactory>
{
    [Fact]
    public async Task StaleBrowserCookieDoesNotOverrideBearerSidForCurrentSession()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        var (token, _) = await RegisterAndLoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("Cookie", "__Host-sd-r-stale=web-stale-refresh-token");

        using var listed = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var sessions = (await listed.Content.ReadFromJsonAsync<SessionInfo[]>())!;
        Assert.NotEmpty(sessions);
        Assert.Single(sessions, value => value.IsCurrent);

        using var revoked = await client.PostAsJsonAsync("/api/auth/sessions/revoke-others", new { });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(sessions.Length - 1, (await revoked.Content.ReadFromJsonAsync<SessionRevokeResponse>())!.Revoked);
        using var remaining = await client.GetAsync("/api/auth/sessions");
        Assert.Single((await remaining.Content.ReadFromJsonAsync<SessionInfo[]>())!);
    }

    [Fact]
    public async Task RepeatedWrongCurrentPasswordsIncrementFailuresAndLockAccount()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        var (token, _) = await RegisterAndLoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/change-password", new
            {
                currentPassword = "Wrong@1234",
                newPassword = "Changed@1234"
            });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await using var scope = factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = await users.FindByEmailAsync(email);
            Assert.NotNull(user);
            Assert.Equal(attempt == 5 ? 0 : attempt, user.AccessFailedCount);
        }

        using (var lockedAttempt = await client.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = "Wrong@1234",
            newPassword = "Changed@1234"
        }))
            Assert.Equal(HttpStatusCode.BadRequest, lockedAttempt.StatusCode);

        await using var finalScope = factory.Services.CreateAsyncScope();
        var db = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var identityUser = await db.Users.SingleAsync(value => value.Email == email);
        Assert.True(identityUser.LockoutEnd > DateTimeOffset.UtcNow);
        var failures = await db.Set<SecurityAuditLog>().Where(value => value.TargetUserId == identityUser.Id
            && value.EventType == "ChangePasswordFailed").ToArrayAsync();
        Assert.Equal(5, failures.Length);
        Assert.All(failures, value => Assert.Equal("InvalidCurrentPassword", value.DetailCode));
        Assert.Contains(await db.Set<SecurityAuditLog>().Where(value => value.TargetUserId == identityUser.Id
            && value.EventType == "AccountLockedOut").ToArrayAsync(), value => value.DetailCode == "LockedOut");
    }

    [Fact]
    public async Task FullPendingVerificationCapacityRejectsIssueAndKeepsResendAccepted()
    {
        var prefix = $"pending-cap-{Guid.NewGuid():N}-";
        await using (var seedScope = factory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var now = DateTime.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.email_verification_codes (id, target_email, created_at, expires_at, next_attempt_at)
                SELECT gen_random_uuid(), {prefix} || sequence::text || '@test.invalid', {now}, {now.AddMinutes(15)}, {now}
                FROM generate_series(1, {EmailVerificationCode.PendingCapacity}) AS sequence
                """);
        }

        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var gateway = scope.ServiceProvider.GetRequiredService<IEmailVerificationGateway>();
                Assert.False(await gateway.IssueAsync($"{prefix}overflow@test.invalid", Guid.NewGuid(), DateTime.UtcNow, default));
            }

            using var client = factory.CreateClient();
            using var first = await client.PostAsJsonAsync("/api/auth/resend-verification", new { email = $"{prefix}unknown@test.invalid" });
            using var second = await client.PostAsJsonAsync("/api/auth/resend-verification", new { email = $"{prefix}other@test.invalid" });
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
            Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        }
        finally
        {
            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM public.email_verification_codes WHERE target_email LIKE {prefix + "%"}");
        }
    }

    [Fact]
    public async Task FailedPasswordUnlockAndInvalidMfaOperationsPersistAuditRowsInPostgres()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        var (token, _) = await RegisterAndLoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        string userId;
        await using (var setupScope = factory.Services.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            userId = (await db.Users.SingleAsync(value => value.Email == email)).Id;
        }

        using (var badPassword = await client.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = "Wrong@1234",
            newPassword = "Changed@1234"
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badPassword.StatusCode);
        }
        await AssertAuditExistsAsync(userId, "ChangePasswordFailed");

        using var setup = await client.PostAsJsonAsync("/api/auth/mfa/setup", new { });
        var setupResponse = (await setup.Content.ReadFromJsonAsync<MfaSetupResponse>())!;
        var wrongCode = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep() + 4);
        using (var failedEnable = await client.PostAsJsonAsync("/api/auth/mfa/enable", new { code = wrongCode }))
            Assert.Equal(HttpStatusCode.BadRequest, failedEnable.StatusCode);
        await AssertAuditExistsAsync(userId, "MfaEnableFailed");

        using var enabled = await client.PostAsJsonAsync("/api/auth/mfa/enable", new
        {
            code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep())
        });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        using (var wrongPasswordDisable = await client.PostAsJsonAsync("/api/auth/mfa/disable", new
        {
            currentPassword = "Wrong@1234",
            code = wrongCode,
            useRecoveryCode = false
        }))
            Assert.Equal(HttpStatusCode.BadRequest, wrongPasswordDisable.StatusCode);
        await using (var failureScope = factory.Services.CreateAsyncScope())
        {
            var db = failureScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(value => value.Email == email);
            Assert.Equal(2, user.AccessFailedCount);
            var failure = await db.Set<SecurityAuditLog>().SingleAsync(value => value.TargetUserId == user.Id
                && value.EventType == "MfaDisableFailed" && value.DetailCode == "InvalidPassword");
            Assert.Null(failure.IpAddress);
            Assert.Null(failure.UserAgent);
            Assert.DoesNotContain(email, failure.DetailCode!, StringComparison.OrdinalIgnoreCase);
        }
        using (var failedDisable = await client.PostAsJsonAsync("/api/auth/mfa/disable", new
        {
            currentPassword = "Test@1234",
            code = wrongCode,
            useRecoveryCode = false
        }))
            Assert.Equal(HttpStatusCode.BadRequest, failedDisable.StatusCode);
        await AssertAuditExistsAsync(userId, "MfaDisableFailed");
        using (var failedRecoveryDisable = await client.PostAsJsonAsync("/api/auth/mfa/disable", new
        {
            currentPassword = "Test@1234",
            code = "AAAA-BBBB",
            useRecoveryCode = true
        }))
            Assert.Equal(HttpStatusCode.BadRequest, failedRecoveryDisable.StatusCode);
        await AssertAuditExistsAsync(userId, "MfaDisableFailed");

        using (var failedRegenerate = await client.PostAsJsonAsync("/api/auth/mfa/recovery-codes/regenerate", new { code = wrongCode }))
            Assert.Equal(HttpStatusCode.BadRequest, failedRegenerate.StatusCode);
        await AssertAuditExistsAsync(userId, "MfaRecoveryCodesRegenerationFailed");

        var adminEmail = NewEmail();
        _ = await RegisterAndLoginAsync(client, adminEmail);
        string adminToken;
        string adminId;
        await using (var promoteScope = factory.Services.CreateAsyncScope())
        {
            var db = promoteScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            adminId = (await db.Users.SingleAsync(value => value.Email == adminEmail)).Id;
            var adminGateway = promoteScope.ServiceProvider.GetRequiredService<IUserAdminGateway>();
            Assert.True((await adminGateway.AssignRolesAsync(adminId, [RoleNames.Admin], DateTime.UtcNow, default)).Succeeded);
            var admin = (await promoteScope.ServiceProvider.GetRequiredService<IUserProfileGateway>().FindByIdAsync(adminId, default))!;
            adminToken = promoteScope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>().GenerateToken(admin);
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var unlocked = await client.PostAsync($"/api/users/{userId}/unlock", null);
        Assert.Equal(HttpStatusCode.OK, unlocked.StatusCode);
        await AssertAuditExistsAsync(userId, "UserUnlocked", "Success");
    }

    private async Task AssertAuditExistsAsync(string userId, string eventType, string outcome = "Failure")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await db.Set<SecurityAuditLog>().AsNoTracking().AnyAsync(value =>
            value.TargetUserId == userId && value.EventType == eventType && value.Outcome == outcome));
    }

    [Fact]
    public async Task EmailVerificationBlocksLoginAndResendDoesNotRevealAccounts()
    {
        await using var configured = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Auth:RequireEmailVerification"] = "true" }));
        });
        using var client = configured.CreateClient();
        var email = NewEmail();

        using var registration = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email,
            password = "Test@1234",
            fullName = "Unverified User"
        });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var registered = await registration.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.True(registered!.RequiresEmailVerification);
        Assert.Null(registered.Token);
        var firstCode = await ReadVerificationCodeAsync(configured, email);
        await using (var queueScope = configured.Services.CreateAsyncScope())
        {
            var queueDb = queueScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var queueUser = await queueDb.Users.SingleAsync(value => value.Email == email);
            var queuedCode = await queueDb.Set<EmailVerificationCode>().SingleAsync(value => value.UserId == queueUser.Id);
            Assert.NotNull(queuedCode.ProtectedCode);
            Assert.NotEqual(firstCode, queuedCode.ProtectedCode);
        }

        using var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Wrong@1234" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        using var blockedLogin = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        Assert.Equal(HttpStatusCode.Forbidden, blockedLogin.StatusCode);
        Assert.Equal("EmailNotVerified", (await blockedLogin.Content.ReadFromJsonAsync<ErrorResponse>())!.Error);
        using var longUserAgentLogin = await LoginWithUserAgentAsync(client, email, "Test@1234", new string('x', 300));
        Assert.Equal(HttpStatusCode.Forbidden, longUserAgentLogin.StatusCode);
        Assert.Equal("EmailNotVerified", (await longUserAgentLogin.Content.ReadFromJsonAsync<ErrorResponse>())!.Error);
        var wrongCode = firstCode == "000000" ? "000001" : "000000";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var failedVerification = await client.PostAsJsonAsync("/api/auth/verify-email", new { email, code = wrongCode });
            Assert.Equal(HttpStatusCode.BadRequest, failedVerification.StatusCode);
        }
        using var oldCodeAfterLockout = await client.PostAsJsonAsync("/api/auth/verify-email", new { email, code = firstCode });
        Assert.Equal(HttpStatusCode.BadRequest, oldCodeAfterLockout.StatusCode);

        using var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new { email });
        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        var verificationCode = await ReadVerificationCodeAsync(configured, email);
        Assert.NotEqual(firstCode, verificationCode);
        var unknownEmail = NewEmail();
        using var unknownResend = await client.PostAsJsonAsync("/api/auth/resend-verification", new { email = unknownEmail });
        Assert.Equal(resend.StatusCode, unknownResend.StatusCode);
        await using (var unknownScope = configured.Services.CreateAsyncScope())
        {
            var unknownDb = unknownScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var unknownQueueRow = await unknownDb.Set<EmailVerificationCode>().SingleAsync(value => value.TargetEmail == unknownEmail);
            Assert.Null(unknownQueueRow.UserId);
            Assert.Null(unknownQueueRow.CodeHash);
            Assert.Null(unknownQueueRow.ProtectedCode);
        }

        using var verification = await client.PostAsJsonAsync("/api/auth/verify-email", new { email, code = verificationCode });
        Assert.Equal(HttpStatusCode.OK, verification.StatusCode);
        using var replay = await client.PostAsJsonAsync("/api/auth/verify-email", new { email, code = verificationCode });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False((await login.Content.ReadFromJsonAsync<AuthResponse>())!.RequiresMfa);

        await using var scope = configured.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = await db.Users.SingleAsync(value => value.Email == email);
        var codeRow = await db.Set<EmailVerificationCode>().OrderByDescending(value => value.CreatedAt).FirstAsync(value => value.UserId == user.Id);
        Assert.True(user.EmailConfirmed);
        Assert.NotEqual(verificationCode, codeRow.CodeHash);
        Assert.NotNull(codeRow.UsedAt);
        var events = await db.Set<SecurityAuditLog>().Where(value => value.TargetUserId == user.Id).ToArrayAsync();
        Assert.Contains(events, value => value.EventType == "EmailVerified");
        Assert.DoesNotContain(events, value => value.DetailCode?.Contains(verificationCode, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task MfaLoginRejectsChallengesWhenUserIsDisabledOrLockedAfterPasswordStep()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        var (token, _) = await RegisterAndLoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var setup = await client.PostAsJsonAsync("/api/auth/mfa/setup", new { });
        var setupResponse = (await setup.Content.ReadFromJsonAsync<MfaSetupResponse>())!;
        using var enable = await client.PostAsJsonAsync("/api/auth/mfa/enable", new
        {
            code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep())
        });
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        using var firstStep = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var lockedChallenge = (await firstStep.Content.ReadFromJsonAsync<AuthResponse>())!;
        string userId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(value => value.Email == email);
            userId = user.Id;
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.MaxValue;
            await db.SaveChangesAsync();
        }
        using var lockedCompletion = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = lockedChallenge.MfaChallengeToken,
            code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep() + 1)
        });
        Assert.Equal(HttpStatusCode.Unauthorized, lockedCompletion.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(value => value.Id == userId);
            user.LockoutEnd = null;
            await db.SaveChangesAsync();
        }
        using var secondStep = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var disabledChallenge = (await secondStep.Content.ReadFromJsonAsync<AuthResponse>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<IUserAdminGateway>();
            var result = await admin.SetUserStatusAsync(userId, false, DateTime.UtcNow, default);
            Assert.True(result.Succeeded);
        }
        using var disabledCompletion = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = disabledChallenge.MfaChallengeToken,
            code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep() + 1)
        });
        Assert.Equal(HttpStatusCode.Unauthorized, disabledCompletion.StatusCode);
        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.NotNull(await finalDb.Set<MfaLoginChallenge>().Where(value => value.UserId == userId)
            .OrderByDescending(value => value.CreatedAt).Select(value => value.ConsumedAt).FirstAsync());
    }

    [Fact]
    public async Task BrowserSessionMarkersTrackCurrentRefreshCookieThroughSessionManagement()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });
        var email = NewEmail();
        var (token, _) = await RegisterAndLoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var setup = await client.PostAsJsonAsync("/api/auth/mfa/setup", new { });
        var setupResponse = (await setup.Content.ReadFromJsonAsync<MfaSetupResponse>())!;
        using var enable = await client.PostAsJsonAsync("/api/auth/mfa/enable", new
        {
            code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep())
        });
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("X-Web-Session", "1");
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var challenge = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.True(challenge.RequiresMfa);
        Assert.Equal("no-store", login.Headers.CacheControl?.ToString());
        client.DefaultRequestHeaders.Remove("X-Web-Session");
        using var complete = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = challenge.MfaChallengeToken,
            code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep() + 1)
        });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var authenticated = (await complete.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.StartsWith("web-", authenticated.Token, StringComparison.Ordinal);
        Assert.Equal("no-store", complete.Headers.CacheControl?.ToString());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authenticated.Token);
        using var before = await client.GetAsync("/api/auth/sessions");
        var sessions = (await before.Content.ReadFromJsonAsync<SessionInfo[]>())!;
        Assert.Contains(sessions, value => value.IsCurrent);
        using var revokedOthers = await client.PostAsJsonAsync("/api/auth/sessions/revoke-others", new { });
        Assert.Equal(HttpStatusCode.OK, revokedOthers.StatusCode);
        Assert.Equal(1, (await revokedOthers.Content.ReadFromJsonAsync<SessionRevokeResponse>())!.Revoked);
        using var after = await client.GetAsync("/api/auth/sessions");
        Assert.True(Assert.Single((await after.Content.ReadFromJsonAsync<SessionInfo[]>())!).IsCurrent);
    }

    [Fact]
    public async Task MfaUsesEncryptedSecretRecoveryCodesReplayProtectionAndChallengeLockout()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        var (token, _) = await RegisterAndLoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var setup = await client.PostAsJsonAsync("/api/auth/mfa/setup", new { });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.Equal("no-store", setup.Headers.CacheControl?.ToString());
        var setupResponse = Assert.IsType<MfaSetupResponse>(await setup.Content.ReadFromJsonAsync<MfaSetupResponse>());
        Assert.StartsWith("otpauth://totp/SupportFlowAI%3A", setupResponse.OtpAuthUri, StringComparison.Ordinal);
        var currentCode = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep());
        using var enable = await client.PostAsJsonAsync("/api/auth/mfa/enable", new { code = currentCode });
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        Assert.Equal("no-store", enable.Headers.CacheControl?.ToString());
        var recoveryCodes = (await enable.Content.ReadFromJsonAsync<RecoveryCodesResponse>())!.RecoveryCodes;
        Assert.Equal(10, recoveryCodes.Length);
        Assert.All(recoveryCodes, value => Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}$", value));
        var regenerationStep = CurrentStep() + 1;
        using var regenerate = await client.PostAsJsonAsync("/api/auth/mfa/recovery-codes/regenerate", new
        {
            code = TotpAuthenticator.Generate(setupResponse.Secret, regenerationStep)
        });
        Assert.Equal(HttpStatusCode.OK, regenerate.StatusCode);
        Assert.Equal("no-store", regenerate.Headers.CacheControl?.ToString());
        var regeneratedCodes = (await regenerate.Content.ReadFromJsonAsync<RecoveryCodesResponse>())!.RecoveryCodes;
        Assert.Equal(10, regeneratedCodes.Length);
        Assert.NotEqual(recoveryCodes, regeneratedCodes);
        using var nullMfaCode = await client.PostAsJsonAsync("/api/auth/mfa/recovery-codes/regenerate", new { code = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, nullMfaCode.StatusCode);
        Assert.NotEqual(HttpStatusCode.InternalServerError, nullMfaCode.StatusCode);
        await WaitForTotpStepAsync(regenerationStep);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(value => value.Email == email);
            var settings = await db.Set<UserMfaSettings>().SingleAsync(value => value.UserId == user.Id);
            Assert.True(settings.IsEnabled);
            Assert.NotEqual(setupResponse.Secret, settings.EncryptedSecret);
            var storedCodes = await db.Set<UserMfaRecoveryCode>().Where(value => value.UserId == user.Id).ToArrayAsync();
            Assert.Equal(10, storedCodes.Length);
            Assert.DoesNotContain(storedCodes, value => recoveryCodes.Contains(value.CodeHash, StringComparer.Ordinal));
        }

        client.DefaultRequestHeaders.Authorization = null;
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var challenge = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.True(challenge.RequiresMfa);
        Assert.Equal(300, challenge.MfaChallengeExpiresInSeconds);
        Assert.Null(challenge.Token);
        Assert.Null(challenge.RefreshToken);

        var code = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep() + 1);
        using var completed = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = challenge.MfaChallengeToken,
            code
        });
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var authenticated = (await completed.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.False(authenticated.RequiresMfa);
        Assert.NotNull(authenticated.Token);

        using var replayLogin = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var replayChallenge = (await replayLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        using var replay = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = replayChallenge.MfaChallengeToken,
            code
        });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        using var recoveryLogin = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var recoveryChallenge = (await recoveryLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        using var recovery = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = recoveryChallenge.MfaChallengeToken,
            code = regeneratedCodes[0],
            useRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);

        using var reusedRecoveryLogin = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var reusedRecoveryChallenge = (await reusedRecoveryLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        using var reusedRecovery = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = reusedRecoveryChallenge.MfaChallengeToken,
            code = regeneratedCodes[0],
            useRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.Unauthorized, reusedRecovery.StatusCode);

        using var lockoutLogin = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });
        var lockoutChallenge = (await lockoutLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        var validCodeAfterLockout = TotpAuthenticator.Generate(setupResponse.Secret, CurrentStep() + 1);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var failed = await client.PostAsJsonAsync("/api/auth/login/mfa", new
            {
                mfaChallengeToken = lockoutChallenge.MfaChallengeToken,
                code = "bad"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(value => value.Email == email);
            var challengeRow = await db.Set<MfaLoginChallenge>().SingleAsync(value => value.UserId == user.Id && value.FailedAttempts == 5);
            Assert.Equal(5, challengeRow.FailedAttempts);
            Assert.Contains(await db.Set<SecurityAuditLog>().Where(value => value.TargetUserId == challengeRow.UserId).ToArrayAsync(),
                value => value.EventType == "MfaChallengeFailed");
        }
        using var sixthAttempt = await client.PostAsJsonAsync("/api/auth/login/mfa", new
        {
            mfaChallengeToken = lockoutChallenge.MfaChallengeToken,
            code = validCodeAfterLockout
        });
        Assert.Equal(HttpStatusCode.Unauthorized, sixthAttempt.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authenticated.Token);
        using var disable = await client.PostAsJsonAsync("/api/auth/mfa/disable", new
        {
            currentPassword = "Test@1234",
            code = regeneratedCodes[1],
            useRecoveryCode = true
        });
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var finalUser = await finalDb.Users.SingleAsync(value => value.Email == email);
        Assert.False(await finalDb.Set<UserMfaSettings>().Where(value => value.UserId == finalUser.Id).Select(value => value.IsEnabled).SingleAsync());
        Assert.Empty(await finalDb.Set<UserMfaRecoveryCode>().Where(value => value.UserId == finalUser.Id).ToArrayAsync());
        Assert.Contains(await finalDb.Set<SecurityAuditLog>().Where(value => value.TargetUserId == finalUser.Id).ToArrayAsync(),
            value => value.EventType == "MfaDisabled");
        Assert.Contains(await finalDb.Set<SecurityAuditLog>().Where(value => value.TargetUserId == finalUser.Id).ToArrayAsync(),
            value => value.EventType == "MfaRecoveryCodesRegenerated");
    }

    [Fact]
    public async Task SessionsAreScopedByUserAndCanBeRevokedIndividuallyOrInBulk()
    {
        using var client = factory.CreateClient();
        var firstEmail = NewEmail();
        var secondEmail = NewEmail();
        await CreateVerifiedUserAsync(firstEmail);
        await CreateVerifiedUserAsync(secondEmail);
        using var firstLogin = await LoginAsync(client, firstEmail, "Test@1234", "device-one");
        var firstSessionAuth = Assert.IsType<AuthResponse>(await firstLogin.Content.ReadFromJsonAsync<AuthResponse>());
        using var secondLogin = await LoginAsync(client, firstEmail, "Test@1234", "device-two");
        var secondSessionAuth = Assert.IsType<AuthResponse>(await secondLogin.Content.ReadFromJsonAsync<AuthResponse>());
        using var otherLogin = await LoginAsync(client, secondEmail, "Test@1234", "other-user-device");
        var otherSessionAuth = Assert.IsType<AuthResponse>(await otherLogin.Content.ReadFromJsonAsync<AuthResponse>());
        using var rotated = await RefreshAsync(client, secondSessionAuth.RefreshToken!, "device-two-refresh");
        var currentSessionAuth = Assert.IsType<AuthResponse>(await rotated.Content.ReadFromJsonAsync<AuthResponse>());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", firstSessionAuth.Token);
        client.DefaultRequestHeaders.Remove("X-Refresh-Token");
        client.DefaultRequestHeaders.Add("X-Refresh-Token", currentSessionAuth.RefreshToken!);
        using var listed = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var sessions = (await listed.Content.ReadFromJsonAsync<SessionInfo[]>())!;
        Assert.Equal(2, sessions.Length);
        Assert.Contains(sessions, value => value.IsCurrent && value.DeviceInfo == "device-two-refresh");
        Assert.Contains(sessions, value => value.DeviceInfo == "device-one");
        Assert.All(sessions, value => Assert.True(value.IpAddress is null or { Length: <= 64 }));

        using var idor = await client.DeleteAsync($"/api/auth/sessions/{await OtherUserSessionIdAsync(client, otherSessionAuth.Token!, otherSessionAuth.RefreshToken!)}");
        Assert.Equal(HttpStatusCode.NotFound, idor.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", currentSessionAuth.Token);
        client.DefaultRequestHeaders.Add("X-Refresh-Token", currentSessionAuth.RefreshToken!);
        using var revokeOthers = await client.PostAsJsonAsync("/api/auth/sessions/revoke-others", new { });
        Assert.Equal(HttpStatusCode.OK, revokeOthers.StatusCode);
        Assert.Equal(1, (await revokeOthers.Content.ReadFromJsonAsync<SessionRevokeResponse>())!.Revoked);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", firstSessionAuth.Token);
        using var revokedBearer = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, revokedBearer.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", currentSessionAuth.Token);
        using var afterRevokeOthers = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, afterRevokeOthers.StatusCode);
        var remaining = (await afterRevokeOthers.Content.ReadFromJsonAsync<SessionInfo[]>())!;
        var current = Assert.Single(remaining);
        Assert.True(current.IsCurrent);
        Assert.Equal("device-two-refresh", current.DeviceInfo);

        using var revoked = await client.DeleteAsync($"/api/auth/sessions/{current.SessionId}");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        using var empty = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, empty.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = await db.Users.SingleAsync(value => value.Email == firstEmail);
        var events = await db.Set<SecurityAuditLog>().Where(value => value.TargetUserId == user.Id).ToArrayAsync();
        Assert.Contains(events, value => value.EventType == "SessionRevoked");
        Assert.Contains(events, value => value.EventType == "OtherSessionsRevoked");
    }

    [Fact]
    public async Task RevokeOthersWithBearerOnlyKeepsSidSessionAndImmediatelyRejectsOtherJwt()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        await CreateVerifiedUserAsync(email);
        using var firstLogin = await LoginAsync(client, email, "Test@1234", "bearer-first");
        var first = Assert.IsType<AuthResponse>(await firstLogin.Content.ReadFromJsonAsync<AuthResponse>());
        using var currentLogin = await LoginAsync(client, email, "Test@1234", "bearer-current");
        var current = Assert.IsType<AuthResponse>(await currentLogin.Content.ReadFromJsonAsync<AuthResponse>());

        client.DefaultRequestHeaders.Remove("X-Refresh-Token");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        using var revoke = await client.PostAsJsonAsync("/api/auth/sessions/revoke-others", new { });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(1, (await revoke.Content.ReadFromJsonAsync<SessionRevokeResponse>())!.Revoked);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.Token);
        using var oldJwt = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, oldJwt.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        using var currentJwt = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, currentJwt.StatusCode);
        Assert.True(Assert.Single((await currentJwt.Content.ReadFromJsonAsync<SessionInfo[]>())!).IsCurrent);
    }

    [Fact]
    public async Task DeleteSessionImmediatelyRejectsItsJwtAndLeavesOtherSessionActive()
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        await CreateVerifiedUserAsync(email);
        using var firstLogin = await LoginAsync(client, email, "Test@1234", "delete-first");
        var first = Assert.IsType<AuthResponse>(await firstLogin.Content.ReadFromJsonAsync<AuthResponse>());
        using var secondLogin = await LoginAsync(client, email, "Test@1234", "delete-current");
        var current = Assert.IsType<AuthResponse>(await secondLogin.Content.ReadFromJsonAsync<AuthResponse>());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        client.DefaultRequestHeaders.Remove("X-Refresh-Token");
        client.DefaultRequestHeaders.Add("X-Refresh-Token", current.RefreshToken!);
        using var listed = await client.GetAsync("/api/auth/sessions");
        var sessions = (await listed.Content.ReadFromJsonAsync<SessionInfo[]>())!;
        var revoked = Assert.Single(sessions, session => session.DeviceInfo == "delete-first");
        using var delete = await client.DeleteAsync($"/api/auth/sessions/{revoked.SessionId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.Token);
        using var revokedJwt = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, revokedJwt.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        using var activeJwt = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, activeJwt.StatusCode);
        Assert.Single((await activeJwt.Content.ReadFromJsonAsync<SessionInfo[]>())!);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("other-user")]
    public async Task InvalidRefreshHeaderFallsBackToSidForListingAndRevokeOthers(string state)
    {
        using var client = factory.CreateClient();
        var email = NewEmail();
        var otherEmail = NewEmail();
        await CreateVerifiedUserAsync(email);
        await CreateVerifiedUserAsync(otherEmail);
        using var firstLogin = await LoginAsync(client, email, "Test@1234", "sid-current");
        var current = Assert.IsType<AuthResponse>(await firstLogin.Content.ReadFromJsonAsync<AuthResponse>());
        using var secondLogin = await LoginAsync(client, email, "Test@1234", "sid-other");
        var other = Assert.IsType<AuthResponse>(await secondLogin.Content.ReadFromJsonAsync<AuthResponse>());
        var rawInvalid = $"invalid-{Guid.NewGuid():N}";

        if (state != "unknown")
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ownerId = state == "other-user"
                ? await db.Users.Where(user => user.Email == otherEmail).Select(user => user.Id).SingleAsync()
                : current.User!.UserId;
            var createdAt = state == "expired" ? DateTime.UtcNow.Subtract(RefreshToken.Lifetime).AddMinutes(-1) : DateTime.UtcNow;
            var invalid = RefreshToken.Issue(ownerId, TokenHasher.Hash(rawInvalid), createdAt);
            if (state == "revoked") invalid.Revoke(DateTime.UtcNow);
            db.RefreshTokens.Add(invalid);
            await db.SaveChangesAsync();
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        client.DefaultRequestHeaders.Remove("X-Refresh-Token");
        client.DefaultRequestHeaders.Add("X-Refresh-Token", rawInvalid);
        using var listed = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Contains((await listed.Content.ReadFromJsonAsync<SessionInfo[]>())!, session => session.IsCurrent);

        using var revoked = await client.PostAsJsonAsync("/api/auth/sessions/revoke-others", new { });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(1, (await revoked.Content.ReadFromJsonAsync<SessionRevokeResponse>())!.Revoked);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", other.Token);
        using var otherJwt = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, otherJwt.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        using var currentJwt = await client.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, currentJwt.StatusCode);
    }

    [Fact]
    public async Task MustChangePasswordBlocksBusinessRoutesButAllowsMeAndPasswordChange()
    {
        using var client = factory.CreateClient();
        using var adminLogin = await LoginAsync(client, "admin@test.com", "Test@1234");
        var admin = (await adminLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin.Token);
        var email = NewEmail();
        using var created = await client.PostAsJsonAsync("/api/admin/users", new
        {
            email,
            roles = new[] { "requester" },
            initialPassword = "Temporary123!",
            sendInvite = false
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        using var login = await LoginAsync(client, email, "Temporary123!");
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);

        using var blockedTickets = await client.GetAsync("/api/tickets/me");
        Assert.Equal(HttpStatusCode.Forbidden, blockedTickets.StatusCode);
        using var problem = JsonDocument.Parse(await blockedTickets.Content.ReadAsStringAsync());
        Assert.Equal("must_change_password", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal("application/problem+json", blockedTickets.Content.Headers.ContentType?.MediaType);
        Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("traceId").GetString()));
        using var blockedMfa = await client.PostAsJsonAsync("/api/auth/mfa/setup", new { });
        Assert.Equal(HttpStatusCode.Forbidden, blockedMfa.StatusCode);
        using var blockedKnowledge = await client.GetAsync("/api/knowledge/articles");
        Assert.Equal(HttpStatusCode.Forbidden, blockedKnowledge.StatusCode);
        using var knowledgeProblem = JsonDocument.Parse(await blockedKnowledge.Content.ReadAsStringAsync());
        Assert.Equal("must_change_password", knowledgeProblem.RootElement.GetProperty("code").GetString());
        using var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        using var changed = await client.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = "Temporary123!",
            newPassword = "Changed123!"
        });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        using var renewedLogin = await LoginAsync(client, email, "Changed123!");
        var renewed = (await renewedLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.Token);
        using var reopenedTickets = await client.GetAsync("/api/tickets/me");
        Assert.Equal(HttpStatusCode.OK, reopenedTickets.StatusCode);
    }

    [Fact]
    public async Task AdminCreatedInitialPasswordRequiresChangeAndAuditLogsAreScopedAndPaged()
    {
        using var client = factory.CreateClient();
        using var adminLogin = await LoginAsync(client, "admin@test.com", "Test@1234");
        var admin = (await adminLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin.Token);
        var email = NewEmail();
        using var created = await client.PostAsJsonAsync("/api/admin/users", new
        {
            email,
            roles = new[] { "requester" },
            initialPassword = "Temporary123!",
            sendInvite = false
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdUser = (await created.Content.ReadFromJsonAsync<AdminCreateUserResponse>())!;

        client.DefaultRequestHeaders.Authorization = null;
        using var login = await LoginAsync(client, email, "Temporary123!");
        var userAuth = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.True(userAuth.User!.MustChangePassword);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userAuth.Token);
        using var changed = await client.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = "Temporary123!",
            newPassword = "Changed123!"
        });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var renewedLogin = await LoginAsync(client, email, "Changed123!");
        var renewedUserAuth = (await renewedLogin.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewedUserAuth.Token);
        using var me = await client.GetAsync("/api/auth/me");
        var currentUser = (await me.Content.ReadFromJsonAsync<UserInfo>())!;
        Assert.False(currentUser.MustChangePassword);

        using var ownEvents = await client.GetAsync("/api/auth/me/security-events?eventType=AdminUserCreated");
        Assert.Equal(HttpStatusCode.OK, ownEvents.StatusCode);
        var ownPage = (await ownEvents.Content.ReadFromJsonAsync<SecurityAuditLogPage>())!;
        Assert.Contains(ownPage.Items, value => value.TargetUserId == createdUser.UserId);
        using var userOverflow = await client.GetAsync("/api/auth/me/security-events?page=2147483647&pageSize=100");
        Assert.Equal(HttpStatusCode.BadRequest, userOverflow.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin.Token);
        using var filtered = await client.GetAsync($"/api/admin/security-audit-logs?eventType=AdminUserCreated&userId={createdUser.UserId}&outcome=Success");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        var adminPage = (await filtered.Content.ReadFromJsonAsync<SecurityAuditLogPage>())!;
        Assert.Contains(adminPage.Items, value => value.TargetUserId == createdUser.UserId);
        using var adminOverflow = await client.GetAsync("/api/admin/security-audit-logs?page=2147483647&pageSize=100");
        Assert.Equal(HttpStatusCode.BadRequest, adminOverflow.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var storedUser = await db.Users.SingleAsync(value => value.Id == createdUser.UserId);
        Assert.True(storedUser.EmailConfirmed);
        Assert.Contains(await db.Set<SecurityAuditLog>().Where(value => value.TargetUserId == createdUser.UserId).ToArrayAsync(),
            value => value.EventType == "PasswordChanged");
    }

    [Fact]
    public async Task PasswordResetClearsMustChangePasswordAndWritesAuditEvent()
    {
        var email = NewEmail();
        await CreateVerifiedUserAsync(email);
        var now = DateTime.UtcNow;
        const string code = "624813";
        string userId;
        string codeHash;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(value => value.Email == email);
            userId = user.Id;
            var profile = UserProfile.Create(user.Id, null, now);
            profile.SetMustChangePassword(true, now);
            db.Set<UserProfile>().Add(profile);
            codeHash = scope.ServiceProvider.GetRequiredService<IOtpCodeProtector>()
                .Hash(email, OtpCode.ResetPasswordPurpose, code);
            db.Set<OtpCode>().Add(OtpCode.Issue(email, OtpCode.ResetPasswordPurpose, codeHash, now));
            await db.SaveChangesAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var reset = scope.ServiceProvider.GetRequiredService<IPasswordResetGateway>();
            var result = await reset.ResetWithOtpAsync(email, codeHash, "AfterReset123!", now);
            Assert.True(result.Succeeded);
        }

        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await finalDb.Set<UserProfile>().Where(value => value.UserId == userId)
            .Select(value => value.MustChangePassword).SingleAsync());
        Assert.Contains(await finalDb.Set<SecurityAuditLog>().Where(value => value.TargetUserId == userId).ToArrayAsync(),
            value => value.EventType == "PasswordResetCompleted");
    }

    private static string NewEmail() => $"enterprise-{Guid.NewGuid():N}@example.test";
    private static long CurrentStep() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;

    private static async Task WaitForTotpStepAsync(long step)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(35);
        while (CurrentStep() < step && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(100);
        Assert.True(CurrentStep() >= step);
    }

    private static async Task<(string Token, string RefreshToken)> RegisterAndLoginAsync(HttpClient client, string email)
    {
        using var registration = await client.PostAsJsonAsync("/api/auth/register", new { email, password = "Test@1234" });
        registration.EnsureSuccessStatusCode();
        using var login = await LoginAsync(client, email, "Test@1234");
        var response = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        return (response.Token!, response.RefreshToken!);
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password, string? userAgent = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email, password })
        };
        if (userAgent is not null) request.Headers.UserAgent.ParseAdd(userAgent);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> LoginWithUserAgentAsync(HttpClient client, string email, string password, string userAgent)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email, password })
        };
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refreshToken, string userAgent)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh")
        {
            Content = JsonContent.Create(new { refreshToken })
        };
        request.Headers.UserAgent.ParseAdd(userAgent);
        return await client.SendAsync(request);
    }

    private async Task CreateVerifiedUserAsync(string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAuthAccountGateway>();
        Assert.NotNull((await accounts.CreateRequesterAsync(email, "Test@1234", null, true, default)).User);
    }

    private static async Task<string> ReadVerificationCodeAsync(WebApplicationFactory<ServiceDesk.Api.Program> application, string email)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<IEmailVerificationGateway>();
        var claim = await gateway.ClaimAsync(DateTime.UtcNow, default);
        Assert.NotNull(claim);
        Assert.Equal(email.Trim().ToLowerInvariant(), claim.TargetEmail);
        var protector = scope.ServiceProvider.GetRequiredService<IOtpCodeProtector>();
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var hash = protector.Hash(claim.TargetEmail, "EmailVerification", code);
        var protectedCode = protector.Protect(claim.TargetEmail, claim.Id, code);
        Assert.True(await gateway.PrepareDeliveryAsync(claim.Id, claim.LeaseId!.Value, hash, protectedCode,
            DateTime.UtcNow, default));
        return code;
    }

    private static async Task<Guid> OtherUserSessionIdAsync(HttpClient client, string token, string refreshToken)
    {
        var previous = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Remove("X-Refresh-Token");
        client.DefaultRequestHeaders.Add("X-Refresh-Token", refreshToken);
        using var sessionsResponse = await client.GetAsync("/api/auth/sessions");
        var session = Assert.Single((await sessionsResponse.Content.ReadFromJsonAsync<SessionInfo[]>())!);
        client.DefaultRequestHeaders.Authorization = previous;
        client.DefaultRequestHeaders.Remove("X-Refresh-Token");
        return session.SessionId;
    }

    private sealed record AuthResponse(string? Token, string? RefreshToken, UserInfo? User,
        bool? RequiresEmailVerification = null, bool? RequiresMfa = null, string? MfaChallengeToken = null,
        int? MfaChallengeExpiresInSeconds = null);
    private sealed record ErrorResponse(string? Error);
}
