namespace ServiceDesk.Modules.Identity.Domain;

public sealed class UserProfile
{
    private UserProfile() { }

    public string UserId { get; private set; } = string.Empty;
    public Guid? DepartmentId { get; private set; }
    public string? AvatarUrl { get; private set; }
    public string? AvatarStorageKey { get; private set; }
    public bool MustChangePassword { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public Department? Department { get; private set; }

    public static UserProfile Create(string userId, Guid? departmentId, DateTime updatedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return new UserProfile { UserId = userId, DepartmentId = departmentId, UpdatedAt = updatedAt };
    }

    public void SetDepartment(Guid? departmentId, DateTime updatedAt)
    {
        DepartmentId = departmentId;
        UpdatedAt = updatedAt;
    }

    public void SetAvatar(string? avatarUrl, string? avatarStorageKey, DateTime updatedAt)
    {
        AvatarUrl = avatarUrl;
        AvatarStorageKey = avatarStorageKey;
        UpdatedAt = updatedAt;
    }

    public void SetMustChangePassword(bool value, DateTime updatedAt)
    {
        MustChangePassword = value;
        UpdatedAt = updatedAt;
    }
}
