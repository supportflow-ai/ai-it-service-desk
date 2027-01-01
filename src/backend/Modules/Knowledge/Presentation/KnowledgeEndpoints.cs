using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Knowledge.Domain;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.Knowledge.Presentation;

/// <summary>Request body tạo bản nháp bài viết tri thức.</summary>
public record CreateDraftArticleRequest(string Title, string Content, IReadOnlyList<string>? Tags = null, ArticleVisibility? Visibility = null);

/// <summary>Request body cập nhật bản nháp bài viết tri thức.</summary>
public record UpdateDraftArticleRequest(string Title, string Content, IReadOnlyList<string>? Tags = null, uint? ExpectedRevision = null, ArticleVisibility? Visibility = null);

/// <summary>Request body xuất bản bài viết tri thức.</summary>
public record PublishArticleRequest(uint? ExpectedRevision = null);

/// <summary>Request body tái xuất bản bài viết tri thức.</summary>
public record RepublishArticleRequest(string Title, string Content, IReadOnlyList<string>? Tags = null, uint? ExpectedRevision = null, ArticleVisibility? Visibility = null);

/// <summary>Request body lưu trữ bài viết tri thức.</summary>
public record ArchiveArticleRequest(uint? ExpectedRevision = null);

/// <summary>Request body khôi phục bài viết tri thức từ trạng thái lưu trữ về nháp.</summary>
public record UnarchiveArticleRequest(uint? ExpectedRevision = null);
public record ArticleVoteRequest(bool IsHelpful);

/// <summary>
/// Định nghĩa các API endpoints cho phân hệ tri thức (Knowledge Base).
/// Áp dụng bộ lọc lỗi ApiErrorFilter để chuẩn hóa các lỗi nghiệp vụ về mã HTTP tương ứng.
/// </summary>
public static partial class KnowledgeEndpoints
{
    private const string DomainNamespace = "ServiceDesk.Modules.Knowledge.Domain";

    public static IEndpointRouteBuilder MapKnowledgeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/knowledge/articles")
            .WithTags("Knowledge")
            .AddEndpointFilter<ApiErrorFilter>()
            .AddEndpointFilter(async (ctx, next) =>
            {
                try
                {
                    return await next(ctx);
                }
                // Chỉ vi phạm quy tắc trạng thái của bài viết (Knowledge.Domain) thành 422 kèm thông điệp;
                // InvalidOperationException từ adapter, EF Core hay thư viện để lại cho lỗi 500 chung, không lộ thông điệp.
                catch (InvalidOperationException ex) when (ExceptionOrigin.IsRaisedIn(ex, DomainNamespace))
                {
                    return Results.UnprocessableEntity(ApiErrorFilter.Payload(ctx.HttpContext, 422, ex.Message));
                }
            });

        // Thứ tự đăng ký giữ nguyên để tài liệu OpenAPI không đổi.
        MapKnowledgeAuthoring(group);
        MapKnowledgeLifecycle(group);
        MapKnowledgeReading(group, app);

        return app;
    }
}
