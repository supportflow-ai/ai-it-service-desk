using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ServiceDesk.Api.Endpoints;

internal sealed class ClassifyDraftRequestMetadataFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (operation.OperationId != "ClassifyDraftTicket") return;

        var requestSchema = operation.RequestBody.Content["application/json"].Schema;
        var reference = requestSchema.Reference ?? requestSchema.AllOf.Single().Reference;
        var schema = context.SchemaRepository.Schemas[reference.Id];

        DocumentTrimmedField(schema, "title", "Tiêu đề phải có nội dung và tối đa 200 ký tự sau Trim().");
        DocumentTrimmedField(schema, "description", "Mô tả phải có nội dung và tối đa 10000 ký tự sau Trim().");
    }

    private static void DocumentTrimmedField(OpenApiSchema schema, string name, string description)
    {
        schema.Required.Add(name);
        var property = schema.Properties[name];
        property.Nullable = false;
        property.Description = description;
    }
}
