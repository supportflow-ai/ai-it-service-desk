using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;

namespace ServiceDesk.Modules.AIAssistance.Application.Rag;

public interface IGetTicketRagSuggestions
{
    Task<RagSuggestionView> ExecuteAsync(Guid ticketId, CancellationToken cancellationToken = default);
}

internal sealed class GetTicketRagSuggestionsUseCase(
    ITicketTriageBridge ticketBridge,
    ICurrentUser currentUser,
    IClock clock) : IGetTicketRagSuggestions
{
    public async Task<RagSuggestionView> ExecuteAsync(Guid ticketId, CancellationToken cancellationToken = default)
    {
        _ = AuthenticatedActor.RequireId(currentUser);
        if (!currentUser.IsInRole(RoleNames.Agent) && !currentUser.IsInRole(RoleNames.Admin))
            throw new UnauthorizedAccessException("Chỉ kỹ thuật viên hoặc quản trị viên mới được xem gợi ý RAG.");

        var snapshot = await ticketBridge.GetSnapshotAsync(ticketId, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy vé hỗ trợ có mã {ticketId}.");
        if (!snapshot.CanTriage)
            throw new UnauthorizedAccessException("Bạn không có quyền truy cập gợi ý RAG cho vé hỗ trợ này.");

        // Khi chưa có nguồn tri thức được index vào vector store, trả NoEvidence chuẩn hợp đồng (không báo lỗi 500).
        return new RagSuggestionView(
            Outcome: "NoEvidence",
            Answer: null,
            Citations: [],
            Model: null,
            Confidence: null,
            Score: null,
            GeneratedAt: clock.UtcNow.UtcDateTime);
    }
}
