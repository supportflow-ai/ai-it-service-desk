namespace ServiceDesk.Modules.Knowledge.Domain;

/// <summary>
/// Phạm vi hiển thị của bài viết tri thức (Knowledge Base Article).
/// </summary>
public enum ArticleVisibility
{
    /// <summary>Hiển thị cho mọi người dùng (kể cả Requester) khi ở trạng thái Published.</summary>
    Public = 0,

    /// <summary>Chỉ Agent và Admin đọc được (runbook/SOP nội bộ).</summary>
    Internal = 1
}
