using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ServiceDesk.Api.OpenApi;

internal sealed class SessionMetadataFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (operation.OperationId == "CreateTicket")
        {
            operation.Parameters.Add(new OpenApiParameter
            {
                In = ParameterLocation.Header, Name = "Idempotency-Key", Required = false,
                Schema = new OpenApiSchema { Type = "string" },
                Description = "Optional key used to safely retry ticket creation."
            });
            return;
        }

        if (operation.OperationId is not ("Register" or "Login" or "LoginWithMfa" or "RefreshToken" or "RevokeToken")) return;
        operation.Parameters.Add(new OpenApiParameter
        {
            In = ParameterLocation.Header, Name = "X-Web-Session", Required = false,
            Schema = new OpenApiSchema { Type = "string", Pattern = "^1$" },
            Example = new Microsoft.OpenApi.Any.OpenApiString("1"),
            Description = (operation.OperationId == "LoginWithMfa" ? "Uses the browser-session flag saved by /login; this header is ignored here. " : string.Empty) +
                "Omit for Bearer clients (token = JWT, refreshToken = opaque secret). " +
                "Web: send 1. Fields carry CSRF proofs matching ^web-[0-9a-f]{32}\\.[0-9A-F]{64}$ with the same id. " +
                "Example: Authorization: Bearer web-" + new string('a', 32) + "." + new string('B', 64) +
                ". Send refresh proof in refreshToken with cookies for refresh/revoke. Refresh token may be absent on registration."
        });
        foreach (var (status, response) in operation.Responses)
        {
            if (status == "401") response.Description = "Invalid credentials or missing/mismatched refresh cookie and proof.";
            if (!status.StartsWith('2')) continue;
            response.Headers["Set-Cookie"] = new OpenApiHeader
            {
                Schema = new OpenApiSchema { Type = "string" },
                Description = "Web only: __Host-sd-a-{id} and, when issued, __Host-sd-r-{id}. HttpOnly, Secure, SameSite=Strict, Path=/. Revoke clears matched cookies and always returns 204 for valid request bodies."
            };
        }
    }
}
