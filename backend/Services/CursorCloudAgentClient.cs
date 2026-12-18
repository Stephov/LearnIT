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

        try
        {
            await CancelLeftoverRunsAsync(timeoutCts.Token);

            agentId = settings.CursorAgentId ?? session.AgentId;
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
                    logger.LogWarning("Cursor 409 agent_busy — cancelling leftover run and retrying once.");
                    await CancelLeftoverRunsAsync(timeoutCts.Token);
                    follow = await PostRunAsync(agentId, prompt, timeoutCts.Token);
                    if (follow is null)
                    {
                        return null;
                    }

                    if (follow.Value.StatusCode == 409 && string.IsNullOrWhiteSpace(settings.CursorAgentId))
                    {
                        logger.LogWarning("Cursor still busy after cancel; creating a new agent.");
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
                return await WaitForResultAsync(agentId, runId, timeoutCts.Token);
            }

            return await CreateAndWaitAsync(prompt, timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning(
                "Cursor CompleteAsync canceled/timed out after {Seconds}s. Cancelling leftover agent run.",
                settings.CursorPollSeconds);
            await CancelRunBestEffortAsync(agentId, runId ?? session.RunId);
            if (!settings.CursorAgentIdPresent && !string.IsNullOrWhiteSpace(agentId))
            {
                session.ClearIfMatches(agentId);
            }

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cursor Cloud Agents call failed (secret values are not logged).");
            await CancelRunBestEffortAsync(agentId, runId ?? session.RunId);
            return null;
        }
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
            logger.LogInformation(
                "Cursor poll status={Status} elapsed={Elapsed:0.0}s",
                string.IsNullOrEmpty(status) ? "?" : status,
                (DateTime.UtcNow - started).TotalSeconds);

            if (status.Equals("FINISHED", StringComparison.OrdinalIgnoreCase))
            {
                var result = ReadString(polled.Value.Body, "result") ?? ReadString(polled.Value.Body, "run", "result");
                logger.LogInformation("Cursor run finished, resultLength={Length}", result?.Length ?? 0);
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

    private async Task CancelLeftoverRunsAsync(CancellationToken cancellationToken)
    {
        var agentId = settings.CursorAgentId ?? session.AgentId;
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }

        var knownRun = session.RunId;
        if (!string.IsNullOrWhiteSpace(knownRun) && await IsActiveRunAsync(agentId, knownRun, cancellationToken))
        {
            logger.LogWarning("Cursor leftover run {RunId} is still active — cancelling.", knownRun);
            await CancelRunBestEffortAsync(agentId, knownRun);
        }

        var listed = await SendAsync(
            HttpMethod.Get,
            $"v1/agents/{Uri.EscapeDataString(agentId)}/runs?limit=5",
            null,
            cancellationToken);
        if (listed is null || listed.Value.StatusCode is < 200 or >= 300)
        {
            return;
        }

        foreach (var (id, status) in ReadRunItems(listed.Value.Body))
        {
            if (IsActiveStatus(status))
            {
                logger.LogWarning("Cursor leftover listed run {RunId} status={Status} — cancelling.", id, status);
                await CancelRunBestEffortAsync(agentId, id);
            }
        }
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

    private async Task CancelRunBestEffortAsync(string? agentId, string? runId)
    {
        if (string.IsNullOrWhiteSpace(agentId) || string.IsNullOrWhiteSpace(runId))
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var path = $"v1/agents/{Uri.EscapeDataString(agentId)}/runs/{Uri.EscapeDataString(runId)}/cancel";
            var canceled = await SendAsync(HttpMethod.Post, path, new { }, cts.Token);
            logger.LogInformation(
                "Cursor cancel POST {Path} -> {Status}",
                path,
                canceled?.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cursor cancel leftover run failed (secrets not logged).");
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Cursor cancel leftover run timed out.");
        }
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

    private static List<(string Id, string Status)> ReadRunItems(string json)
    {
        var result = new List<(string Id, string Status)>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement array;
            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                array = items;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                array = doc.RootElement;
            }
            else
            {
                return result;
            }

            foreach (var el in array.EnumerateArray())
            {
                var id = el.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var status = el.TryGetProperty("status", out var stEl) ? stEl.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(id))
                {
                    result.Add((id, status));
                }
            }
        }
        catch (JsonException)
        {
            return result;
        }

        return result;
    }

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
