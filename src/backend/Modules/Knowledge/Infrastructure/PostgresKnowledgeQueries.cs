using Microsoft.EntityFrameworkCore;
using ServiceDesk.Modules.Knowledge.Application.Authorization;
using ServiceDesk.Modules.Knowledge.Application.Contracts;
using ServiceDesk.Modules.Knowledge.Application.Ports;
using ServiceDesk.Modules.Knowledge.Domain;

namespace ServiceDesk.Modules.Knowledge.Infrastructure;

/// <summary>
/// Cài đặt cổng truy vấn dữ liệu Knowledge Base trực tiếp từ PostgreSQL (Read-only queries):
/// - Chi tiết bài viết theo Id có kiểm tra phạm vi đọc (Public, Author, Staff) và Visibility.
/// - Tìm kiếm bài viết đã xuất bản (SearchPublishedAsync) có PostgreSQL FTS (tsvector + immutable_unaccent + GIN + ts_rank) kèm fallback ILike.
/// - Tìm kiếm danh sách bài viết dành cho Agent/Admin kèm bộ lọc trạng thái và Visibility (SearchStaffAsync).
/// </summary>
internal sealed class PostgresKnowledgeQueries(DbContext context) : IKnowledgeQueries
{
    private readonly DbContext _context = context;

    public async Task<ArticleDto?> GetByIdAsync(Guid id, KnowledgeReadScope scope, CancellationToken cancellationToken = default)
    {
        var query = _context.Set<Article>().AsNoTracking().Where(a => a.Id == id);

        query = ApplyScope(query, scope);

        return await ProjectToDto(query, UserIdFor(scope)).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<PagedArticleResult> SearchPublishedAsync(
        string? query,
        string? tag,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default,
        Guid? userId = null)
    {
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Max(1, pageSize);

        if (_context.Database.IsNpgsql() && !string.IsNullOrWhiteSpace(query))
        {
            var ftsResult = await TrySearchWithFtsAsync(
                query.Trim(),
                tag,
                status: ArticleStatus.Published,
                visibility: ArticleVisibility.Public,
                scope: new KnowledgeReadScope.Public(),
                userId,
                orderByPublished: true,
                safePage,
                safePageSize,
                cancellationToken);
            if (ftsResult is not null)
            {
                return ftsResult;
            }
        }

        var queryable = _context.Set<Article>().AsNoTracking()
            .Where(a => a.Status == ArticleStatus.Published && a.Visibility == ArticleVisibility.Public);

        queryable = ApplySearchFilters(queryable, query, tag);

        var totalCount = await queryable.CountAsync(cancellationToken);
        var totalPages = (int)Math.Ceiling((double)totalCount / safePageSize);

        var items = await ProjectToDto(
            queryable
                .OrderByDescending(a => a.PublishedAt)
                .ThenByDescending(a => a.CreatedAt)
                .ThenBy(a => a.Id)
                .Skip(checked((safePage - 1) * safePageSize))
                .Take(safePageSize), userId)
            .ToListAsync(cancellationToken);

        return new PagedArticleResult(items, safePage, safePageSize, totalCount, totalPages);
    }

    public async Task<PagedArticleResult> SearchStaffAsync(
        string? query,
        string? tag,
        ArticleStatus? status,
        ArticleVisibility? visibility,
        KnowledgeReadScope scope,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Max(1, pageSize);

        if (scope is KnowledgeReadScope.Public && visibility == ArticleVisibility.Internal)
        {
            return new PagedArticleResult([], safePage, safePageSize, 0, 0);
        }

        if (_context.Database.IsNpgsql() && !string.IsNullOrWhiteSpace(query))
        {
            var ftsResult = await TrySearchWithFtsAsync(
                query.Trim(),
                tag,
                status,
                visibility,
                scope,
                UserIdFor(scope),
                orderByPublished: false,
                safePage,
                safePageSize,
                cancellationToken);
            if (ftsResult is not null)
            {
                return ftsResult;
            }
        }

        var queryable = ApplyScope(_context.Set<Article>().AsNoTracking(), scope);

        if (status.HasValue)
        {
            queryable = queryable.Where(a => a.Status == status.Value);
        }

        if (visibility.HasValue)
        {
            queryable = queryable.Where(a => a.Visibility == visibility.Value);
        }

        queryable = ApplySearchFilters(queryable, query, tag);

        var totalCount = await queryable.CountAsync(cancellationToken);
        var totalPages = (int)Math.Ceiling((double)totalCount / safePageSize);

        var items = await ProjectToDto(
            queryable
                .OrderByDescending(a => a.UpdatedAt)
                .ThenByDescending(a => a.CreatedAt)
                .ThenBy(a => a.Id)
                .Skip(checked((safePage - 1) * safePageSize))
                .Take(safePageSize), UserIdFor(scope))
            .ToListAsync(cancellationToken);

        return new PagedArticleResult(items, safePage, safePageSize, totalCount, totalPages);
    }

    public async Task<IReadOnlyList<ArticleVersionDto>> GetVersionsAsync(Guid articleId, KnowledgeReadScope scope, CancellationToken cancellationToken = default)
    {
        var articleQuery = ApplyScope(_context.Set<Article>().AsNoTracking().Where(a => a.Id == articleId), scope);

        var exists = await articleQuery.AnyAsync(cancellationToken);
        if (!exists) return [];

        var versions = _context.Set<ArticleVersion>().AsNoTracking()
            .Where(v => v.ArticleId == articleId);
        if (scope is KnowledgeReadScope.Public)
            versions = versions.Where(v => v.Visibility == ArticleVisibility.Public);

        return await versions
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

    public async Task<IReadOnlyList<TagSummaryDto>> GetTagsAsync(KnowledgeReadScope scope, CancellationToken cancellationToken = default)
    {
        var includeInternal = scope is not KnowledgeReadScope.Public;

        return await _context.Set<ArticleTag>().AsNoTracking()
            .Where(t => _context.Set<Article>().Any(a =>
                a.Id == t.ArticleId &&
                a.Status == ArticleStatus.Published &&
                (includeInternal || a.Visibility == ArticleVisibility.Public)))
            .GroupBy(t => t.Name)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .Select(g => new TagSummaryDto(g.Key, g.Count()))
            .ToListAsync(cancellationToken);
    }

    private async Task<PagedArticleResult?> TrySearchWithFtsAsync(
        string trimmedQuery,
        string? tag,
        ArticleStatus? status,
        ArticleVisibility? visibility,
        KnowledgeReadScope scope,
        Guid? userId,
        bool orderByPublished,
        int safePage,
        int safePageSize,
        CancellationToken cancellationToken)
    {
        var lexemeCount = await _context.Database
            .SqlQuery<int>($"SELECT numnode(plainto_tsquery('simple', public.immutable_unaccent({trimmedQuery}))) AS \"Value\"")
            .SingleAsync(cancellationToken);

        // Input toàn ký tự đặc biệt không sinh lexeme -> fallback sang ILike an toàn.
        if (lexemeCount == 0)
        {
            return null;
        }

        var isPublic = scope is KnowledgeReadScope.Public;
        var isAuthor = scope is KnowledgeReadScope.Author;
        var authorId = scope is KnowledgeReadScope.Author author ? author.AuthorId : Guid.Empty;
        var publishedStatus = (int)ArticleStatus.Published;
        var publicVisibility = (int)ArticleVisibility.Public;
        var hasStatus = status.HasValue;
        var statusValue = status.HasValue ? (int)status.Value : 0;
        var hasVisibility = visibility.HasValue;
        var visibilityValue = visibility.HasValue ? (int)visibility.Value : 0;
        var hasTag = !string.IsNullOrWhiteSpace(tag);
        var normalizedTag = hasTag ? tag!.Trim().ToLowerInvariant() : string.Empty;
        var offset = checked((safePage - 1) * safePageSize);

        var totalCount = await _context.Database
            .SqlQuery<int>($"""
                SELECT COUNT(*)::integer AS "Value"
                FROM public.articles a
                CROSS JOIN (SELECT plainto_tsquery('simple', public.immutable_unaccent({trimmedQuery})) AS ts_query) q
                WHERE a.search_vector @@ q.ts_query
                  AND (
                    ({isPublic} AND a.status = {publishedStatus} AND a.visibility = {publicVisibility})
                    OR ({isAuthor} AND (a.status = {publishedStatus} OR a.author_id = {authorId}))
                    OR (NOT {isPublic} AND NOT {isAuthor})
                  )
                  AND (NOT {hasStatus} OR a.status = {statusValue})
                  AND (NOT {hasVisibility} OR a.visibility = {visibilityValue})
                  AND (NOT {hasTag} OR EXISTS (
                    SELECT 1 FROM public.article_tags t
                    WHERE t.article_id = a."Id" AND t.name = {normalizedTag}
                  ))
                """)
            .SingleAsync(cancellationToken);

        var totalPages = (int)Math.Ceiling((double)totalCount / safePageSize);
        if (totalCount == 0 || offset >= totalCount)
        {
            return new PagedArticleResult([], safePage, safePageSize, totalCount, totalPages);
        }

        var orderedIds = await _context.Database
            .SqlQuery<Guid>($"""
                SELECT a."Id" AS "Value"
                FROM public.articles a
                CROSS JOIN (SELECT plainto_tsquery('simple', public.immutable_unaccent({trimmedQuery})) AS ts_query) q
                WHERE a.search_vector @@ q.ts_query
                  AND (
                    ({isPublic} AND a.status = {publishedStatus} AND a.visibility = {publicVisibility})
                    OR ({isAuthor} AND (a.status = {publishedStatus} OR a.author_id = {authorId}))
                    OR (NOT {isPublic} AND NOT {isAuthor})
                  )
                  AND (NOT {hasStatus} OR a.status = {statusValue})
                  AND (NOT {hasVisibility} OR a.visibility = {visibilityValue})
                  AND (NOT {hasTag} OR EXISTS (
                    SELECT 1 FROM public.article_tags t
                    WHERE t.article_id = a."Id" AND t.name = {normalizedTag}
                  ))
                ORDER BY
                  ts_rank(a.search_vector, q.ts_query) DESC,
                  CASE WHEN {orderByPublished} THEN a.published_at ELSE a.updated_at END DESC NULLS LAST,
                  a.created_at DESC,
                  a."Id" ASC
                OFFSET {offset} LIMIT {safePageSize}
                """)
            .ToListAsync(cancellationToken);

        if (orderedIds.Count == 0)
        {
            return new PagedArticleResult([], safePage, safePageSize, totalCount, totalPages);
        }

        var rows = await ProjectToDto(_context.Set<Article>().AsNoTracking().Where(a => orderedIds.Contains(a.Id)), userId)
            .ToDictionaryAsync(a => a.Id, cancellationToken);

        var items = orderedIds
            .Where(rows.ContainsKey)
            .Select(id => rows[id])
            .ToList();

        return new PagedArticleResult(items, safePage, safePageSize, totalCount, totalPages);
    }

    private static IQueryable<Article> ApplyScope(IQueryable<Article> query, KnowledgeReadScope scope) =>
        scope switch
        {
            KnowledgeReadScope.Public => query.Where(a => a.Status == ArticleStatus.Published && a.Visibility == ArticleVisibility.Public),
            KnowledgeReadScope.Author author => query.Where(a => a.Status == ArticleStatus.Published || a.AuthorId == author.AuthorId),
            KnowledgeReadScope.Staff => query,
            _ => throw new ArgumentException("Yêu cầu phạm vi quyền đọc hợp lệ.", nameof(scope))
        };

    private static IQueryable<Article> ApplySearchFilters(IQueryable<Article> queryable, string? query, string? tag)
    {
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

        return queryable;
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private IQueryable<ArticleDto> ProjectToDto(IQueryable<Article> query, Guid? userId = null) =>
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
            a.ArchivedAt,
            a.Visibility,
            _context.Set<ArticleVote>().Count(vote => vote.ArticleId == a.Id && vote.IsHelpful),
            _context.Set<ArticleVote>().Count(vote => vote.ArticleId == a.Id && !vote.IsHelpful),
            userId.HasValue
                ? _context.Set<ArticleVote>().Where(vote => vote.ArticleId == a.Id && vote.UserId == userId.Value)
                    .Select(vote => (bool?)vote.IsHelpful).FirstOrDefault()
                : null
        ));

    private static Guid? UserIdFor(KnowledgeReadScope scope) => scope switch
    {
        KnowledgeReadScope.Public value => value.UserId,
        KnowledgeReadScope.Staff value => value.UserId,
        KnowledgeReadScope.Author value => value.AuthorId,
        _ => null
    };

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
        a.ArchivedAt,
        a.Visibility
    );
}
