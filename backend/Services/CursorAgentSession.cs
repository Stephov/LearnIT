namespace LearnIT.Api.Services;

public sealed class CursorAgentSession
{
    private readonly object _gate = new();
    private string? _agentId;
    private string? _runId;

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

    public string? RunId
    {
        get
        {
            lock (_gate)
            {
                return _runId;
            }
        }
        set
        {
            lock (_gate)
            {
                _runId = value;
            }
        }
    }

    public void Remember(string? agentId, string? runId)
    {
        lock (_gate)
        {
            _agentId = agentId;
            _runId = runId;
        }
    }

    public void ClearIfMatches(string agentId)
    {
        lock (_gate)
        {
            if (_agentId == agentId)
            {
                _agentId = null;
                _runId = null;
            }
        }
    }
}
