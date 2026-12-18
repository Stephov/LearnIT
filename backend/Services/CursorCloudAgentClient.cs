using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LearnIT.Api.Services;

public sealed class CursorCloudAgentClient(
    HttpClient http,
    LlmSettings settings,
    CursorAgentSession session,
    ILogger<CursorCloudAgentClient> logger) : ILlmClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public bool IsConfigured => settings.CursorKeyPresent;

    public string ProviderName => "Cursor Cloud Agents";

    public LlmDiagnostics Diagnostics => new(
        IsConfigured: settings.CursorKeyPresent,
        ProviderName: ProviderName,
        OpenAiApiKeyPresent: settings.OpenAiApiKey is not null,
        LearnItLlmApiKeyPresent: settings.LearnItLlmApiKey is not null,
        CursorApiKeyPresent: settings.CursorKeyPresent,
        CursorAgentIdPresent: settings.CursorAgentIdPresent || !string.IsNullOrWhiteSpace(session.AgentId),
        CursorRepoUrlPresent: settings.CursorRepoUrlPresent,
        KeySourceName: settings.CursorKeyPresent ? LlmEnvironment.CursorApiKey : null,
        Model: settings.CursorModel ?? "default",
        BaseUrl: TrimSlash(settings.CursorBaseUrl));

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            logger.LogInformation("Cursor skipped: CURSOR_API_KEY is not set (user-secrets / env / Cursor:ApiKey).");
            return null;
        }

        http.BaseAddress ??= new Uri(TrimSlash(settings.CursorBaseUrl) + "/");

        var prompt = $"""
            {systemPrompt}

            {userPrompt}

            Не создавай файлы, ветки и pull request. Не вызывай инструменты репозитория. Ответь только текстом JSON.
            """;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(settings.CursorPollSeconds));
        string? agentId = null;
        string? runId = null;
        session.Begin(settings.CursorPollSeconds, "creating");

        try
        {
            agentId = settings.CursorAgentId ?? session.AgentId;
            runId = session.RunId;
            if (!string.IsNullOrWhiteSpace(agentId)
                && !string.IsNullOrWhiteSpace(runId)
                && await IsActiveRunAsync(agentId, runId, timeoutCts.Token))
            {
                logger.LogInformation(
                    "Cursor leftover run is still RUNNING/CREATING — resuming poll, not cancelling. CURSOR_API_KEY is present.");
                session.Remember(agentId, runId);
                session.SetPhase("running", "RUNNING");
                var resumed = await WaitForResultAsync(agentId, runId, timeoutCts.Token);
                if (!string.IsNullOrWhiteSpace(resumed))
                {
                    return resumed;
                }
            }

            session.SetPhase("creating");

            if (!string.IsNullOrWhiteSpace(agentId))
            {
                logger.LogInformation(
                    "Cursor follow-up: POST /v1/agents/{{id}}/runs agentIdSet={AgentSet} repoSet={RepoSet} model={Model} budget={Seconds}s",
                    true,
                    settings.CursorRepoUrlPresent,
                    settings.CursorModel ?? "default",
                    settings.CursorPollSeconds);

                var follow = await PostRunAsync(agentId, prompt, timeoutCts.Token);
                if (follow is null)
                {
                    return null;
                }

                if (follow.Value.StatusCode == 404 && string.IsNullOrWhiteSpace(settings.CursorAgentId))
                {
                    logger.LogInformation("Cursor cached agent was not found; creating a new no-repo agent.");
                    session.ClearIfMatches(agentId);
                    return await CreateAndWaitAsync(prompt, timeoutCts.Token);
                }

                if (follow.Value.StatusCode == 409)
                {
                    logger.LogWarning("Cursor 409 agent_busy — waiting for leftover run instead of cancelling.");
                    var busyRun = session.RunId;
                    if (!string.IsNullOrWhiteSpace(busyRun))
                    {
                        var waited = await WaitForResultAsync(agentId, busyRun, timeoutCts.Token);
                        if (!string.IsNullOrWhiteSpace(waited))
                        {
                            return waited;
                        }

                        follow = await PostRunAsync(agentId, prompt, timeoutCts.Token);
                        if (follow is null)
                        {
                            return null;
                        }
                    }
                    else if (string.IsNullOrWhiteSpace(settings.CursorAgentId))
                    {
                        logger.LogWarning("Cursor 409 without a known run id; creating a new agent (leftover not cancelled).");
                        session.ClearIfMatches(agentId);
                        return await CreateAndWaitAsync(prompt, timeoutCts.Token);
                    }
                }

                if (follow.Value.StatusCode is < 200 or >= 300)
                {
                    return null;
                }

                runId = ReadString(follow.Value.Body, "run", "id") ?? ReadString(follow.Value.Body, "id");
                if (string.IsNullOrWhiteSpace(runId))
                {
                    logger.LogWarning("Cursor follow-up returned HTTP {Status} without run id.", follow.Value.StatusCode);
                    return null;
                }

                session.Remember(agentId, runId);
                session.SetPhase("polling", "CREATING");
                return await WaitForResultAsync(agentId, runId, timeoutCts.Token);
            }

            return await CreateAndWaitAsync(prompt, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ThrowStillRunning();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            logger.LogWarning(ex, "Cursor Cloud Agents call failed (secret values are not logged). CURSOR_API_KEY is present — not cancelling a RUNNING leftover.");
            session.SetPhase("error");
            return null;
        }
        finally
        {
            var snap = session.Snapshot();
            var elapsed = session.FreezeElapsed();
            logger.LogInformation(
                "Cursor CompleteAsync ended in {Elapsed}s phase={Phase} status={Status}",
                elapsed,
                snap.Phase,
                snap.RunStatus ?? "");
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private void ThrowStillRunning()
    {
        var snap = session.Snapshot();
        var status = string.IsNullOrWhiteSpace(snap.RunStatus) ? "RUNNING" : snap.RunStatus;
        session.SetPhase("timeout", status);
        logger.LogWarning(
            "Cursor CompleteAsync poll budget {Seconds}s exhausted while status={Status} elapsed={Elapsed}s. Leaving leftover run active (not cancelling). CURSOR_API_KEY is present.",
            settings.CursorPollSeconds,
            status,
            session.FreezeElapsed());
        throw new InvalidOperationException(
            $"Агент Cursor всё ещё {status} после {settings.CursorPollSeconds} с. Run не отменён. Подождите и нажмите ещё раз — опрос продолжится. Либо увеличьте CURSOR_POLL_SECONDS.");
    }

    private async Task<string?> CreateAndWaitAsync(string prompt, CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Cursor create: POST /v1/agents noRepo={NoRepo} agentIdEnv={AgentIdEnv} repoSet={RepoSet} model={Model} budget={Seconds}s",
            !settings.CursorRepoUrlPresent,
            settings.CursorAgentIdPresent,
            settings.CursorRepoUrlPresent,
            settings.CursorModel ?? "default",
            settings.CursorPollSeconds);

        var created = await SendAsync(HttpMethod.Post, "v1/agents", BuildCreateBody(prompt), cancellationToken);
        if (created is null || created.Value.StatusCode is < 200 or >= 300)
        {
            return null;
        }

        var agentId = ReadString(created.Value.Body, "agent", "id") ?? ReadString(created.Value.Body, "id");
        var runId = ReadString(created.Value.Body, "run", "id") ?? ReadString(created.Value.Body, "latestRunId");
        if (string.IsNullOrWhiteSpace(agentId) || string.IsNullOrWhiteSpace(runId))
        {
            logger.LogWarning("Cursor create returned HTTP {Status} without agent/run id.", created.Value.StatusCode);
            return null;
        }

        session.Remember(agentId, runId);
        session.SetPhase("polling", "CREATING");
        logger.LogInformation("Cursor agent started, polling run until finished or {Seconds}s.", settings.CursorPollSeconds);
        return await WaitForResultAsync(agentId, runId, cancellationToken);
    }

    private object BuildCreateBody(string prompt)
    {
        var model = string.IsNullOrWhiteSpace(settings.CursorModel)
            ? null
            : new { id = settings.CursorModel };
        var repos = string.IsNullOrWhiteSpace(settings.CursorRepoUrl)
            ? null
            : new[] { new { url = settings.CursorRepoUrl, startingRef = settings.CursorRepoRef } };

        return new
        {
            prompt = new { text = prompt },
            name = "LearnIT",
            model,
            repos,
            autoCreatePR = false
        };
    }

    private async Task<(int StatusCode, string Body)?> PostRunAsync(
        string agentId,
        string prompt,
        CancellationToken cancellationToken) =>
        await SendAsync(
            HttpMethod.Post,
            $"v1/agents/{Uri.EscapeDataString(agentId)}/runs",
            new { prompt = new { text = prompt } },
            cancellationToken);

    private async Task<string?> WaitForResultAsync(string agentId, string runId, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        while (!cancellationToken.IsCancellationRequested)
        {
            var polled = await SendAsync(
                HttpMethod.Get,
                $"v1/agents/{Uri.EscapeDataString(agentId)}/runs/{Uri.EscapeDataString(runId)}",
                null,
                cancellationToken);
            if (polled is null)
            {
                return null;
            }

            if (polled.Value.StatusCode is 429 or >= 500)
            {
                logger.LogWarning(
                    "Cursor poll HTTP {Status} after {Elapsed:0}s — retry.",
                    polled.Value.StatusCode,
                    (DateTime.UtcNow - started).TotalSeconds);
                await Task.Delay(1000, cancellationToken);
                continue;
            }

            if (polled.Value.StatusCode == 404)
            {
                logger.LogWarning("Cursor run not found while polling.");
                return null;
            }

            if (polled.Value.StatusCode is < 200 or >= 300)
            {
                return null;
            }

            var status = ReadStatus(polled.Value.Body) ?? "";
            var phase = status.Equals("CREATING", StringComparison.OrdinalIgnoreCase) ? "creating"
                : status.Equals("RUNNING", StringComparison.OrdinalIgnoreCase) ? "running"
                : "polling";
            session.SetPhase(phase, string.IsNullOrEmpty(status) ? "POLLING" : status);
            logger.LogInformation(
                "Cursor poll status={Status} elapsed={Elapsed:0.0}s",
                string.IsNullOrEmpty(status) ? "?" : status,
                (DateTime.UtcNow - started).TotalSeconds);

            if (status.Equals("FINISHED", StringComparison.OrdinalIgnoreCase))
            {
                var result = ReadString(polled.Value.Body, "result") ?? ReadString(polled.Value.Body, "run", "result");
                session.SetPhase("finished", "FINISHED");
                var totalElapsed = session.FreezeElapsed();
                logger.LogInformation(
                    "Cursor run finished, resultLength={Length} elapsed={Elapsed}s",
                    result?.Length ?? 0,
                    totalElapsed);
                return string.IsNullOrWhiteSpace(result) ? null : result;
            }

            if (IsTerminalFailure(status))
            {
                logger.LogWarning("Cursor run ended with status={Status}", status);
                return null;
            }

            await Task.Delay(1000, cancellationToken);
        }

        throw new OperationCanceledException(cancellationToken);
    }

    private async Task<bool> IsActiveRunAsync(string agentId, string runId, CancellationToken cancellationToken)
    {
        var polled = await SendAsync(
            HttpMethod.Get,
            $"v1/agents/{Uri.EscapeDataString(agentId)}/runs/{Uri.EscapeDataString(runId)}",
            null,
            cancellationToken);
        if (polled is null || polled.Value.StatusCode is < 200 or >= 300)
        {
            return false;
        }

        return IsActiveStatus(ReadStatus(polled.Value.Body));
    }

    private async Task<(int StatusCode, string Body)?> SendAsync(
        HttpMethod method,
        string relativeUrl,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, relativeUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.CursorApiKey);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        var status = (int)response.StatusCode;

        if (!response.IsSuccessStatusCode)
        {
            if (status is 401 or 403)
            {
                logger.LogWarning("Cursor rejected the key or scope. Check the Dashboard service-account key locally; the key is not logged.");
            }

            if (status == 400 && raw.Contains("repo", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning("Cursor asked for a repository. Set CURSOR_REPO_URL (and optional CURSOR_REPO_REF) or reuse CURSOR_AGENT_ID. Build still succeeds without them.");
            }
        }

        return (status, raw ?? "");
    }

    private static bool IsActiveStatus(string? status) =>
        status is not null
        && (status.Equals("CREATING", StringComparison.OrdinalIgnoreCase)
            || status.Equals("RUNNING", StringComparison.OrdinalIgnoreCase));

    private static bool IsTerminalFailure(string status) =>
        status.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
        || status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)
        || status.Equals("CANCELED", StringComparison.OrdinalIgnoreCase)
        || status.Equals("EXPIRED", StringComparison.OrdinalIgnoreCase);

    private static string? ReadStatus(string json) =>
        ReadString(json, "status") ?? ReadString(json, "run", "status");

    private static string? ReadString(string json, params string[] path)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var current = doc.RootElement;
            foreach (var part in path)
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
                {
                    return null;
                }
            }

            return current.ValueKind == JsonValueKind.String ? current.GetString() : current.ToString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string TrimSlash(string value) => value.TrimEnd('/');
}
