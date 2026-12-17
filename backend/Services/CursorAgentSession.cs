namespace LearnIT.Api.Services;

public sealed class CursorAgentSession
{
    private readonly object _gate = new();
    private string? _agentId;

    public string? AgentId
    {
        get
        {
            lock (_gate)
            {
                return _agentId;
            }
        }
        set
        {
            lock (_gate)
            {
                _agentId = value;
            }
        }
    }
}
