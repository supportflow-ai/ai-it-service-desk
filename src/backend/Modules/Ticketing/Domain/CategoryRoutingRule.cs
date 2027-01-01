namespace ServiceDesk.Modules.Ticketing.Domain;

/// <summary>Quy tắc định tuyến danh mục ticket tới nhóm hỗ trợ mặc định.</summary>
public sealed class CategoryRoutingRule
{
    private CategoryRoutingRule()
    {
    }

    public string CategoryId { get; private set; } = string.Empty;
    public Guid SupportTeamId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public DateTime UpdatedAt { get; private set; }

    public static CategoryRoutingRule Create(string categoryId, Guid supportTeamId, bool isActive, DateTime updatedAt)
    {
        if (string.IsNullOrWhiteSpace(categoryId) || categoryId.Length > 20)
            throw new ArgumentException("Category ID must contain 1 to 20 characters.", nameof(categoryId));
        if (supportTeamId == Guid.Empty)
            throw new ArgumentException("Support team ID is required.", nameof(supportTeamId));

        return new CategoryRoutingRule
        {
            CategoryId = categoryId,
            SupportTeamId = supportTeamId,
            IsActive = isActive,
            UpdatedAt = updatedAt
        };
    }
}
