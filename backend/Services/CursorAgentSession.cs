using LearnIT.Api.Dtos;

namespace LearnIT.Api.Services;

public sealed class CursorAgentSession
{
    private readonly object _gate = new();
    private string? _agentId;
    private string? _runId;
    private string _phase = "idle";
    private string? _runStatus;
    private int _budgetSeconds = 180;
    private DateTime _startedUtc = DateTime.UtcNow;
    private int? _frozenElapsed;
    private CancellationTokenSource? _runCts;
    private bool _canceled;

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

    public void Begin(int budgetSeconds, string phase)
    {
        lock (_gate)
        {
            _budgetSeconds = budgetSeconds;
            _startedUtc = DateTime.UtcNow;
            _phase = phase;
            _runStatus = null;
            _frozenElapsed = null;
        }
    }

    public void SetPhase(string phase, string? runStatus = null)
    {
        lock (_gate)
        {
            _phase = phase;
            if (runStatus is not null)
            {
                _runStatus = runStatus;
            }

            if (phase is "finished" or "timeout" or "error" or "canceled")
            {
                FreezeElapsedLocked();
            }
        }
    }

    public CancellationToken StartRun(CancellationToken external)
    {
        lock (_gate)
        {
            TryCancelLocked();
            _runCts?.Dispose();
            _canceled = false;
            _runCts = CancellationTokenSource.CreateLinkedTokenSource(external);
            return _runCts.Token;
        }
    }

    public bool RequestCancel()
    {
        lock (_gate)
        {
            if (_runCts is null)
            {
                return false;
            }

            _canceled = true;
            _phase = "canceling";
            _runStatus = "CANCELED";
            TryCancelLocked();
            return true;
        }
    }

    public bool WasCanceled
    {
        get
        {
            lock (_gate)
            {
                return _canceled;
            }
        }
    }

    public void FinishRun()
    {
        lock (_gate)
        {
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    private void TryCancelLocked()
    {
        try
        {
            _runCts?.Cancel();
        }
        catch
        {
            /* already disposed */
        }
    }

    public int FreezeElapsed()
    {
        lock (_gate)
        {
            return FreezeElapsedLocked();
        }
    }

    /// <summary>
    /// Freeze elapsed as the larger of wall-clock seconds and CLI <c>duration_ms</c>.
    /// </summary>
    public int ApplyCliDuration(int? durationMs)
    {
        lock (_gate)
        {
            var wall = (int)Math.Max(0, (DateTime.UtcNow - _startedUtc).TotalSeconds);
            var fromCli = durationMs is > 0 ? (int)Math.Round(durationMs.Value / 1000.0) : 0;
            _frozenElapsed = Math.Max(wall, fromCli);
            return _frozenElapsed.Value;
        }
    }

    public LlmProgressDto Snapshot()
    {
        lock (_gate)
        {
            var elapsed = _frozenElapsed ?? (int)Math.Max(0, (DateTime.UtcNow - _startedUtc).TotalSeconds);
            var remaining = Math.Max(0, _budgetSeconds - elapsed);
            return new LlmProgressDto(
                _phase,
                _runStatus,
                _budgetSeconds,
                remaining,
                elapsed);
        }
    }

    private int FreezeElapsedLocked()
    {
        _frozenElapsed ??= (int)Math.Max(0, (DateTime.UtcNow - _startedUtc).TotalSeconds);
        return _frozenElapsed.Value;
    }
}
