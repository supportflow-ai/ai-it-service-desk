namespace ServiceDesk.Modules.Knowledge.Application.Authorization;

public abstract record KnowledgeReadScope
{
    public sealed record Public(Guid? UserId = null) : KnowledgeReadScope;
    public sealed record Staff(Guid? UserId = null) : KnowledgeReadScope;
    public sealed record Author(Guid AuthorId) : KnowledgeReadScope;
}
