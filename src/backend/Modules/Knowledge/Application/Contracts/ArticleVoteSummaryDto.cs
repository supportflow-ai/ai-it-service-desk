namespace ServiceDesk.Modules.Knowledge.Application.Contracts;

public sealed record ArticleVoteSummaryDto(int HelpfulCount, int NotHelpfulCount, bool? MyVote);
