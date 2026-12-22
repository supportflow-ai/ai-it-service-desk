namespace ServiceDesk.Modules.Knowledge.Domain;

public sealed class ArticleVote
{
    private ArticleVote() { }

    public Guid ArticleId { get; private set; }
    public Guid UserId { get; private set; }
    public bool IsHelpful { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public static ArticleVote Create(Guid articleId, Guid userId, bool isHelpful, DateTime createdAt) => new()
    {
        ArticleId = articleId,
        UserId = userId,
        IsHelpful = isHelpful,
        CreatedAt = createdAt,
        UpdatedAt = createdAt
    };

    public void Change(bool isHelpful, DateTime updatedAt)
    {
        IsHelpful = isHelpful;
        UpdatedAt = updatedAt;
    }
}
