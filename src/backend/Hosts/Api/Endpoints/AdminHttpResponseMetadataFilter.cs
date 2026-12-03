using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ServiceDesk.Api.Endpoints;

internal sealed class AdminHttpResponseMetadataFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        switch (operation.OperationId)
        {
            case "ExportReport":
                DocumentCsv(operation.Responses["200"]);
                operation.Responses["400"].Content["application/json"] = new OpenApiMediaType
                {
                    Schema = ObjectSchema("error", new OpenApiSchema { Type = "string" })
                };
                DocumentBindingFailure(operation.Responses["400"]);
                break;

            case "UpdateUserStatus":
            case "UnlockUser":
                operation.Responses["200"].Content["application/json"] = new OpenApiMediaType
                {
                    Schema = ObjectSchema("message", new OpenApiSchema { Type = "string" })
                };
                operation.Responses["400"].Content["application/json"] = new OpenApiMediaType
                {
                    Schema = new OpenApiSchema
                    {
                        AnyOf =
                        [
                            ObjectSchema("error", new OpenApiSchema { Type = "string" }),
                            ObjectSchema("errors", new OpenApiSchema
                            {
                                Type = "array",
                                Items = new OpenApiSchema { Type = "string" }
                            })
                        ]
                    }
                };
                if (operation.OperationId == "UpdateUserStatus")
                    DocumentBindingFailure(operation.Responses["400"]);
                break;
        }
    }

    private static void DocumentCsv(OpenApiResponse response)
    {
        response.Description = "Báo cáo CSV mã hóa UTF-8 có BOM.";
        response.Content["text/csv"] = new OpenApiMediaType
        {
            Schema = new OpenApiSchema { Type = "string", Format = "binary" }
        };
        response.Headers["Content-Disposition"] = new OpenApiHeader
        {
            Description = "Tải xuống dưới dạng tệp đính kèm, kèm tên tệp do API cấp.",
            Schema = new OpenApiSchema { Type = "string" }
        };
    }

    private static void DocumentBindingFailure(OpenApiResponse response)
    {
        response.Content["application/problem+json"] = new OpenApiMediaType
        {
            Schema = new OpenApiSchema
            {
                Type = "object",
                Required = new HashSet<string> { "status" },
                Properties = new Dictionary<string, OpenApiSchema>
                {
                    ["status"] = new() { Type = "integer", Format = "int32" },
                    ["title"] = new() { Type = "string" },
                    ["type"] = new() { Type = "string" }
                }
            }
        };
    }

    private static OpenApiSchema ObjectSchema(string property, OpenApiSchema value) => new()
    {
        Type = "object",
        Required = new HashSet<string> { property },
        Properties = new Dictionary<string, OpenApiSchema> { [property] = value }
    };
}
