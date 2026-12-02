using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;

namespace ServiceDesk.Modules.Knowledge.Infrastructure;

/// <summary>
/// Cài đặt cổng truy vấn dữ liệu Knowledge Base trực tiếp từ PostgreSQL (Read-only queries):
/// - Chi tiết bài viết theo Id có kiểm tra phạm vi đọc (Public, Author, Staff).
/// - Tìm kiếm bài viết đã xuất bản (SearchPublishedAsync).
/// - Tìm kiếm danh sách bài viết dành cho Agent/Admin kèm bộ lọc trạng thái (SearchStaffAsync).
/// </summary>
internal sealed class PostgresKnowledgeQueries(DbContext context) : IKnowledgeQueries
{
    private readonly DbContext _context = context;

    public async Task<ArticleDto?> GetByIdAsync(Guid id, KnowledgeReadScope scope, CancellationToken cancellationToken = default)
    {
        var query = _context.Set<Article>().AsNoTracking().Where(a => a.Id == id);

        query = scope switch
        {
            KnowledgeReadScope.Public => query.Where(a => a.Status == ArticleStatus.Published),
            KnowledgeReadScope.Author author => query.Where(a => a.Status == ArticleStatus.Published || a.AuthorId == author.AuthorId),
            KnowledgeReadScope.Staff => query,
            _ => throw new ArgumentException("Yêu cầu phạm vi quyền đọc hợp lệ.", nameof(scope))
        };

        return await ProjectToDto(query).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<PagedArticleResult> SearchPublishedAsync(
        string? query,
        string? tag,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var queryable = _context.Set<Article>().AsNoTracking()
            .Where(a => a.Status == ArticleStatus.Published);

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var normalizedTag = tag.Trim().ToLowerInvariant();
            queryable = queryable.Where(a => a.Tags.Any(t => t.Name == normalizedTag));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{EscapeLike(query.Trim())}%";
            queryable = queryable.Where(a =>
                EF.Functions.ILike(a.Title, pattern, "\\") ||
                EF.Functions.ILike(a.Content, pattern, "\\"));
        }

        var totalCount = await queryable.CountAsync(cancellationToken);
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Max(1, pageSize);
        var totalPages = (int)Math.Ceiling((double)totalCount / safePageSize);

        var items = await ProjectToDto(
            queryable
                .OrderByDescending(a => a.PublishedAt)
                .ThenByDescending(a => a.CreatedAt)
                .Skip(checked((safePage - 1) * safePageSize))
                .Take(safePageSize))
            .ToListAsync(cancellationToken);

        return new PagedArticleResult(items, safePage, safePageSize, totalCount, totalPages);
    }

    public async Task<PagedArticleResult> SearchStaffAsync(
        string? query,
        string? tag,
        ArticleStatus? status,
        KnowledgeReadScope scope,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var queryable = _context.Set<Article>().AsNoTracking();

        queryable = scope switch
        {
            KnowledgeReadScope.Staff => queryable,
            KnowledgeReadScope.Author author => queryable.Where(a => a.Status == ArticleStatus.Published || a.AuthorId == author.AuthorId),
            _ => queryable.Where(a => a.Status == ArticleStatus.Published)
        };

        if (status.HasValue)
        {
            queryable = queryable.Where(a => a.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var normalizedTag = tag.Trim().ToLowerInvariant();
            queryable = queryable.Where(a => a.Tags.Any(t => t.Name == normalizedTag));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{EscapeLike(query.Trim())}%";
            queryable = queryable.Where(a =>
                EF.Functions.ILike(a.Title, pattern, "\\") ||
                EF.Functions.ILike(a.Content, pattern, "\\"));
        }

        var totalCount = await queryable.CountAsync(cancellationToken);
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Max(1, pageSize);
        var totalPages = (int)Math.Ceiling((double)totalCount / safePageSize);

        var items = await ProjectToDto(
            queryable
                .OrderByDescending(a => a.UpdatedAt)
                .ThenByDescending(a => a.CreatedAt)
                .Skip(checked((safePage - 1) * safePageSize))
                .Take(safePageSize))
            .ToListAsync(cancellationToken);

        return new PagedArticleResult(items, safePage, safePageSize, totalCount, totalPages);
    }

    public async Task<IReadOnlyList<ArticleVersionDto>> GetVersionsAsync(Guid articleId, KnowledgeReadScope scope, CancellationToken cancellationToken = default)
    {
        var articleQuery = _context.Set<Article>().AsNoTracking().Where(a => a.Id == articleId);

        articleQuery = scope switch
        {
            KnowledgeReadScope.Public => articleQuery.Where(a => a.Status == ArticleStatus.Published),
            KnowledgeReadScope.Author author => articleQuery.Where(a => a.Status == ArticleStatus.Published || a.AuthorId == author.AuthorId),
            KnowledgeReadScope.Staff => articleQuery,
            _ => throw new ArgumentException("Yêu cầu phạm vi quyền đọc hợp lệ.", nameof(scope))
        };

        var exists = await articleQuery.AnyAsync(cancellationToken);
        if (!exists) return [];

        return await _context.Set<ArticleVersion>().AsNoTracking()
            .Where(v => v.ArticleId == articleId)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new ArticleVersionDto(
                v.Id,
                v.ArticleId,
                v.VersionNumber,
                v.Title,
                v.Content,
                v.PublishedById,
                v.PublishedAt
            ))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TagSummaryDto>> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Set<ArticleTag>().AsNoTracking()
            .Where(t => _context.Set<Article>().Any(a => a.Id == t.ArticleId && a.Status == ArticleStatus.Published))
            .GroupBy(t => t.Name)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .Select(g => new TagSummaryDto(g.Key, g.Count()))
            .ToListAsync(cancellationToken);
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private static IQueryable<ArticleDto> ProjectToDto(IQueryable<Article> query) =>
        query.Select(a => new ArticleDto(
            a.Id,
            a.Title,
            a.Content,
            a.Status,
            a.AuthorId,
            a.Version,
            EF.Property<uint>(a, "xmin"),
            a.Tags.Select(t => t.Name).ToList(),
            a.CreatedAt,
            a.UpdatedAt,
            a.PublishedAt,
            a.ArchivedAt
        ));

    internal static ArticleDto ToDto(Article a, uint revision) => new(
        a.Id,
        a.Title,
        a.Content,
        a.Status,
        a.AuthorId,
        a.Version,
        revision,
        a.Tags.Select(t => t.Name).ToList(),
        a.CreatedAt,
        a.UpdatedAt,
        a.PublishedAt,
        a.ArchivedAt
    );
}
