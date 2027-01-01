using ServiceDesk.Modules.AIAssistance.Application.Contracts;
using ServiceDesk.Modules.AIAssistance.Application.Ports;
using ServiceDesk.SharedKernel.Application;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.AIAssistance.Application.Triage;

public sealed record ClassifyDraftCommand(string Title, string Description, AiClassifierProfile? ClassifierProfile = null);

public interface IClassifyDraft
{
    Task<RequesterTriageView> ExecuteAsync(ClassifyDraftCommand command, CancellationToken cancellationToken = default);
}

internal sealed class ClassifyDraftUseCase(
    ICurrentUser currentUser,
    ITicketClassificationService classificationService) : IClassifyDraft
{
    private const int MaxTitleLength = 200;
    private const int MaxDescriptionLength = 10_000;

    public async Task<RequesterTriageView> ExecuteAsync(
        ClassifyDraftCommand command,
        CancellationToken cancellationToken = default)
    {
        _ = AuthenticatedActor.RequireId(currentUser);

        var title = command.Title?.Trim() ?? string.Empty;
        var description = command.Description?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Tiêu đề phiếu không được để trống.");
        if (title.Length > MaxTitleLength)
            throw new ArgumentException($"Tiêu đề không được vượt quá {MaxTitleLength} ký tự.");
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Mô tả phiếu không được để trống.");
        if (description.Length > MaxDescriptionLength)
            throw new ArgumentException($"Mô tả không được vượt quá {MaxDescriptionLength} ký tự.");

        var request = new TriageRequest
        {
            TicketId = Guid.Empty,
            TicketRevision = 0,
            Title = title,
            Description = description,
            IsDraft = true,
            ClassifierProfile = command.ClassifierProfile
        };

        var result = await classificationService.ClassifyAsync(request, cancellationToken);
        return RequesterTriageView.FromTriageResult(result);
    }
}
