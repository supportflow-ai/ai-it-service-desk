using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[Trait("Category", "Integration")]
public class AuthEndpointTests : IClassFixture<ServiceDeskWebApplicationFactory>
{
    private readonly HttpClient _client;

    public AuthEndpointTests(ServiceDeskWebApplicationFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Register_ValidData_Returns201_WithToken()
    {
        var email = $"test_{Guid.NewGuid():N}@example.com";
        var response = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            email,
            password = "Test@1234",
            fullName = "Test User"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<AuthResponse>();
        body!.Token.Should().NotBeNullOrEmpty();
        body.User!.Email.Should().Be(email);
        body.User.FullName.Should().Be("Test User");
    }

    [Fact]
    public async Task Register_DuplicateEmail_Returns400()
    {
        var email = $"dup_{Guid.NewGuid():N}@example.com";
        await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Test@1234" });

        var response = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Test@1234" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Register_WeakPassword_Returns400()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            email = $"weak_{Guid.NewGuid():N}@example.com",
            password = "short"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Login_ValidCredentials_ReturnsToken()
    {
        var email = $"login_{Guid.NewGuid():N}@example.com";
        await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Test@1234" });

        var response = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "Test@1234" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<AuthResponse>();
        body!.Token.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Login_InvalidPassword_Returns401()
    {
        var email = $"badpwd_{Guid.NewGuid():N}@example.com";
        await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Test@1234" });

        var response = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "WrongPassword1" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_NonExistentUser_Returns401()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "nonexistent@example.com",
            password = "Test@1234"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Me_WithValidToken_ReturnsUserInfo()
    {
        var email = $"me_{Guid.NewGuid():N}@example.com";
        var registerResp = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Test@1234", fullName = "Test User" });
        var registerBody = await registerResp.Content.ReadFromJsonAsync<AuthResponse>();
        var token = registerBody!.Token!;

        _client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        var response = await _client.GetAsync("/api/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<UserInfoResponse>();
        body!.Email.Should().Be(email);
        body.FullName.Should().Be("Test User");

        _client.DefaultRequestHeaders.Authorization = null;
    }

    [Fact]
    public async Task Me_WithoutToken_Returns401()
    {
        var response = await _client.GetAsync("/api/auth/me");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task BrowserSessionRequiresCookieAndMarkerAndRotatesBoth()
    {
        _client.BaseAddress = new Uri("https://localhost");
        _client.DefaultRequestHeaders.Add("X-Web-Session", "1");
        var credentials = new { email = $"session_{Guid.NewGuid():N}@example.com", password = "Test@1234", fullName = "Web" };
        var registration = await _client.PostAsJsonAsync("/api/auth/register", credentials);
        registration.EnsureSuccessStatusCode();
        var login = await _client.PostAsJsonAsync("/api/auth/login", credentials);
        login.EnsureSuccessStatusCode();
        var changes = login.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(changes, c => c.StartsWith("__Host-sd-a-") && c.Contains("expires=Thu, 01 Jan 1970"));
        var cookies = changes.Where(c => !c.Contains("expires=Thu, 01 Jan 1970")).ToArray();
        Assert.Equal(2, cookies.Length);
        foreach (var cookie in cookies)
        {
            Assert.Contains("httponly", cookie.ToLowerInvariant());
            Assert.Contains("secure", cookie.ToLowerInvariant());
            Assert.Contains("samesite=strict", cookie.ToLowerInvariant());
        }

        var pair = await login.Content.ReadFromJsonAsync<BrowserPair>();
        Assert.StartsWith("web-", pair!.Token);
        Assert.StartsWith("web-", pair.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/auth/me")).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new("Bearer", pair.Token);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/auth/me")).StatusCode);
        var forged = await _client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = pair.Token });
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        var refresh = await _client.PostAsJsonAsync("/api/auth/refresh", new { pair.RefreshToken });
        refresh.EnsureSuccessStatusCode();
        var next = await refresh.Content.ReadFromJsonAsync<BrowserPair>();
        Assert.NotEqual(pair.RefreshToken, next!.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.PostAsJsonAsync("/api/auth/refresh", new { pair.RefreshToken })).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new("Bearer", next.Token);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/auth/me")).StatusCode);
        var logout = await _client.PostAsJsonAsync("/api/auth/revoke", new { next.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.PostAsJsonAsync("/api/auth/refresh", new { next.RefreshToken })).StatusCode);
    }

    private sealed record BrowserPair(string Token, string RefreshToken);

    private sealed record AuthResponse(string? Token, UserInfoResponse? User);
    private sealed record UserInfoResponse(string UserId, string Email, string? FullName, string[] Roles);
}
