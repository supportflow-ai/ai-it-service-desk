using Microsoft.Extensions.Options;
using ServiceDesk.Modules.Identity.Application.Ports;
using ServiceDesk.Modules.Identity.Infrastructure.Options;

namespace ServiceDesk.Modules.Identity.Infrastructure.Security;

internal sealed class ConfiguredAuthPolicy(IOptions<AuthOptions> options) : IAuthPolicy
{
    public bool RequireEmailVerification => options.Value.RequireEmailVerification;
}
