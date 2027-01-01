namespace ServiceDesk.Modules.AIAssistance.Application.Ports;

public sealed class RagUpstreamException(string outcome, string code) : Exception(code)
{
    public string Outcome { get; } = outcome;
}
