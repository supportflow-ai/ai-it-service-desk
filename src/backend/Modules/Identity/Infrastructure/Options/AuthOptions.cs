namespace ServiceDesk.Modules.Identity.Infrastructure.Options;

public sealed class AuthOptions
{
    public const string SectionName = "Auth";
    public bool RequireEmailVerification { get; set; } = true;
}
