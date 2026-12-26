namespace ServiceDesk.Modules.Ticketing.Application.Contracts;

public sealed record CategoryRoutingRuleDto(
    string CategoryId,
    Guid SupportTeamId,
    string SupportTeamName,
    string SupportTeamCode,
    bool IsActive,
    DateTime UpdatedAt,
    uint Revision = 0);

public sealed record UpsertCategoryRoutingRuleRequest(Guid SupportTeamId, bool IsActive = true, uint? ExpectedRevision = null);
