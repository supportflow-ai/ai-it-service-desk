using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi.Models;
using ServiceDesk.Api.Authentication;
using ServiceDesk.Api.Endpoints;
using ServiceDesk.Api.Middleware;
using ServiceDesk.Api.OpenApi;
using ServiceDesk.Platform;
using ServiceDesk.Modules.AIAssistance;
using ServiceDesk.Modules.AIAssistance.Presentation;
using ServiceDesk.Modules.Identity;
using ServiceDesk.Modules.Identity.Presentation;
using ServiceDesk.Modules.Knowledge;
using ServiceDesk.Modules.Knowledge.Presentation;
using ServiceDesk.Modules.Notifications;
using ServiceDesk.Modules.Notifications.Presentation;
using ServiceDesk.Modules.Ticketing;
using ServiceDesk.Modules.Ticketing.Presentation;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

var builder = WebApplication.CreateBuilder(args);

// --- Composition root: hạ tầng dùng chung rồi từng module tự đăng ký phần của mình ---
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddIdentityModule(builder.Configuration).AddIdentityStores();
builder.Services.AddTicketingModule();
builder.Services.AddKnowledgeModule();
builder.Services.AddNotificationsModule();
builder.Services.AddAIAssistanceModule(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthRateLimiting(builder.Configuration);
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

builder.Services.AddIdentityAuthentication();

// --- Cấu hình chính sách phân quyền theo vai trò (Authorization Policies) ---
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = options.DefaultPolicy;
    options.AddPolicy(PolicyNames.RequireAdmin, p => p.RequireRole(RoleNames.Admin));
    options.AddPolicy(PolicyNames.RequireAgent, p => p.RequireRole(RoleNames.Agent, RoleNames.Admin));
    options.AddPolicy(PolicyNames.RequireRequester, p => p.RequireRole(RoleNames.Requester, RoleNames.Agent, RoleNames.Admin));
});

// --- Kiểm tra sức khỏe dịch vụ (Health Checks) ---
builder.Services.AddBackendHealthChecks();

// --- Tài liệu hóa API với Swagger / OpenAPI ---
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.OperationFilter<TriageReadResponseFilter>();
    options.OperationFilter<SessionMetadataFilter>();
    options.OperationFilter<AdminHttpResponseMetadataFilter>();
    options.OperationFilter<ClassifyDraftRequestMetadataFilter>();
    options.UseAllOfToExtendReferenceSchemas();
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "AI IT Service Desk API",
        Version = "v1",
        Description = "Hệ thống Quản lý và Tự động hóa Xử lý Yêu cầu IT Nội bộ Ứng dụng AI"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Nhập token JWT Bearer: Bearer {token}"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

// --- Cấu hình CORS (hỗ trợ cả mảng AllowedOrigins:0..n và chuỗi ngăn cách bằng dấu phẩy/chấm phẩy) ---
builder.Services.AddCors();
builder.Services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
    .Configure<IConfiguration, IHostEnvironment>((options, configuration, environment) =>
    {
        if (!ServiceDesk.Api.Program.TryParseAllowedOrigins(configuration, environment, out var origins, out _))
        {
            return;
        }

        if (origins.Length == 0 && (environment.IsDevelopment() || environment.IsEnvironment("Testing")))
        {
            origins = ["http://localhost:5173"];
        }

        if (origins.Length > 0)
        {
            options.AddDefaultPolicy(policy =>
            {
                policy.WithOrigins(origins)
                    .AllowAnyHeader()
                    .WithExposedHeaders("Retry-After")
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        }
    })
    .ValidateOnStart();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>, ServiceDesk.Api.Program.CorsOriginsValidator>();

// --- Cấu hình Forwarded Headers khi chạy sau Reverse Proxy (NGINX) ---
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
        options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
    foreach (var network in builder.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});

// --- Chuẩn hóa thông báo lỗi theo chuẩn RFC 7807 Problem Details ---
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    var problem = context.ProblemDetails;
    problem.Extensions.TryAdd("code", $"http_{problem.Status ?? context.HttpContext.Response.StatusCode}");
    problem.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
});

var app = builder.Build();
app.Services.LogDataProtectionWarningIfUnconfigured();

// --- Pipeline Middleware HTTP ---
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler();
}

app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseMustChangePasswordEnforcement();
app.UseAuthorization();

// Đăng ký các nhóm route API (mỗi module sở hữu endpoint của mình trong thư mục Presentation)
app.MapAuthEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapDiagnosticEndpoints();
}
app.MapTicketEndpoints();
app.MapSupportTeamEndpoints();
app.MapReportEndpoints();
app.MapKnowledgeEndpoints();
app.MapNotificationEndpoints();
app.MapDepartmentEndpoints();
app.MapAiTriageEndpoints();
app.MapAiReportEndpoints();

// Endpoints kiểm tra sức khỏe (công khai có chủ đích cho load balancer / healthcheck)
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();

app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString()
        });
    }
}).AllowAnonymous();

// Endpoint trả về thông tin cơ bản của API
app.MapGet("/api", () => TypedResults.Ok(new ApiInfoResponse(
    "AI IT Service Desk API", "1.0.0-foundation", "running")))
.WithTags("System")
.WithName("GetApiInfo")
.AllowAnonymous();

app.Run();

// Cho phép WebApplicationFactory truy cập Program class trong Integration Tests
namespace ServiceDesk.Api
{
    public partial class Program
    {
        public static bool TryParseAllowedOrigins(IConfiguration configuration, IHostEnvironment environment, out string[] origins, out string? error)
        {
            var rawValues = (configuration.GetSection("AllowedOrigins").Get<string[]>() ?? [])
                .Where(v => !string.IsNullOrEmpty(v))
                .Concat(configuration["AllowedOrigins"] is { Length: > 0 } scalar ? [scalar] : []);

            var normalized = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in rawValues)
            {
                var parts = value!.Split([',', ';'], StringSplitOptions.None);
                if (parts.Any(string.IsNullOrEmpty))
                {
                    origins = [];
                    error = "AllowedOrigins không được có dấu phân cách thừa hoặc phần tử rỗng.";
                    return false;
                }

                foreach (var raw in parts)
                {
                    if (!TryValidateOrigin(raw, environment.IsProduction(), out var origin, out error))
                    {
                        origins = [];
                        return false;
                    }

                    if (seen.Add(origin))
                    {
                        normalized.Add(origin);
                    }
                }
            }

            origins = [.. normalized];
            error = null;
            return true;
        }

        private static bool TryValidateOrigin(string raw, bool requireHttps, out string normalized, out string? error)
        {
            normalized = string.Empty;
            if (raw.Contains('\\', StringComparison.Ordinal))
            {
                error = "AllowedOrigins không được chứa dấu gạch chéo ngược (\\).";
                return false;
            }

            if (raw.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
            {
                error = "AllowedOrigins không được chứa khoảng trắng hoặc ký tự điều khiển.";
                return false;
            }

            if (raw.Contains('*', StringComparison.Ordinal))
            {
                error = "AllowedOrigins không được chứa wildcard (*).";
                return false;
            }

            if (raw.Contains('?', StringComparison.Ordinal) || raw.Contains('#', StringComparison.Ordinal))
            {
                error = "AllowedOrigins không được chứa query hoặc fragment.";
                return false;
            }

            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                error = "AllowedOrigins chứa URL không hợp lệ; mỗi giá trị phải là origin tuyệt đối http hoặc https.";
                return false;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = $"AllowedOrigins chỉ chấp nhận scheme http hoặc https (nhận {uri.Scheme}).";
                return false;
            }

            if (requireHttps && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "AllowedOrigins phải dùng https:// trong Production.";
                return false;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                // Không ghi lại giá trị raw để tránh lộ thông tin xác thực trong log khởi động.
                error = "AllowedOrigins không được chứa thông tin đăng nhập (userinfo).";
                return false;
            }

            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                error = "AllowedOrigins chứa host rỗng hoặc không hợp lệ.";
                return false;
            }

            if (uri.Host.EndsWith(".", StringComparison.Ordinal))
            {
                error = "AllowedOrigins không được có dấu chấm cuối hostname.";
                return false;
            }

            if (uri.AbsolutePath != "/" || raw.EndsWith('/'))
            {
                error = "AllowedOrigins chỉ được chứa scheme, host và port tùy chọn; không được chứa path hoặc dấu / cuối.";
                return false;
            }

            string host;
            try
            {
                host = uri.HostNameType == UriHostNameType.Dns
                    ? new System.Globalization.IdnMapping { UseStd3AsciiRules = true }.GetAscii(uri.Host).ToLowerInvariant()
                    : uri.Host.ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                error = "AllowedOrigins chứa hostname IDN không hợp lệ.";
                return false;
            }
            normalized = $"{uri.Scheme.ToLowerInvariant()}://{host}{(uri.IsDefaultPort ? string.Empty : $":{uri.Port}")}";
            error = null;
            return true;
        }

        public sealed class CorsOriginsValidator(
            IConfiguration configuration,
            IHostEnvironment environment) : Microsoft.Extensions.Options.IValidateOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>
        {
            public Microsoft.Extensions.Options.ValidateOptionsResult Validate(
                string? name,
                Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions options)
            {
                if (!TryParseAllowedOrigins(configuration, environment, out var origins, out var error))
                {
                    return Microsoft.Extensions.Options.ValidateOptionsResult.Fail(error!);
                }

                if (!(environment.IsDevelopment() || environment.IsEnvironment("Testing")) && origins.Length == 0)
                {
                    return Microsoft.Extensions.Options.ValidateOptionsResult.Fail(
                        "AllowedOrigins phải được cấu hình ở môi trường Production hoặc Staging (ví dụ AllowedOrigins__0).");
                }

                return Microsoft.Extensions.Options.ValidateOptionsResult.Success;
            }
        }
    }
}
