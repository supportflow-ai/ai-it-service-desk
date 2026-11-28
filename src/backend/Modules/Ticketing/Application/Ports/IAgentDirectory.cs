namespace ServiceDesk.Modules.Ticketing.Application.Ports;

/// <summary>
/// Cổng tra cứu thông tin nhân viên hỗ trợ (Agent) phục vụ phân công và hiển thị timeline.
/// </summary>
public interface IAgentDirectory
{
    Task<bool> IsAgentAsync(Guid agentId, CancellationToken cancellationToken = default);
    Task<string> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Tên hiển thị theo lô; mọi ID được hỏi đều có mặt trong kết quả.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}
