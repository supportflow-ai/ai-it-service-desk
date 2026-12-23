namespace ServiceDesk.Modules.Identity.Application.Ports;

public interface IAuthPolicy
{
    bool RequireEmailVerification { get; }
}
