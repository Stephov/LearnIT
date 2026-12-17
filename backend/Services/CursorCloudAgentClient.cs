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

            Не создавай файлы, ветки и pull request. Не вызывай инструменты репозитория. Ответь только текстом.
            """;

        try
        {
            var agentId = settings.CursorAgentId ?? session.AgentId;
            string? runId;

            if (!string.IsNullOrWhiteSpace(agentId))
            {
                logger.LogInformation(
                    "Cursor follow-up: POST /v1/agents/{{id}}/runs agentIdSet={AgentSet} repoSet={RepoSet} model={Model}",
                    true,
                    settings.CursorRepoUrlPresent,
                    settings.CursorModel ?? "default");
                var follow = await SendAsync(
                    HttpMethod.Post,
                    $"v1/agents/{Uri.EscapeDataString(agentId)}/runs",
                    new { prompt = new { text = prompt } },
                    cancellationToken);
                if (follow is null)
                {
                    return null;
                }

                if (follow.Value.StatusCode == 404 && string.IsNullOrWhiteSpace(settings.CursorAgentId))
                {
                    logger.LogInformation("Cursor cached agent was not found; creating a new no-repo agent.");
                    session.AgentId = null;
                    return await CreateAndWaitAsync(prompt, cancellationToken);
                }

                runId = ReadString(follow.Value.Body, "run", "id") ?? ReadString(follow.Value.Body, "id");
                if (string.IsNullOrWhiteSpace(runId))
                {
                    logger.LogWarning("Cursor follow-up returned HTTP {Status} without run id.", follow.Value.StatusCode);
                    return null;
                }
            }
            else
            {
                return await CreateAndWaitAsync(prompt, cancellationToken);
            }

            return await WaitForResultAsync(agentId!, runId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cursor Cloud Agents call failed (secret values are not logged).");
            return null;
        }
    }

    private async Task<string?> CreateAndWaitAsync(string prompt, CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Cursor create: POST /v1/agents noRepo={NoRepo} agentIdEnv={AgentIdEnv} repoSet={RepoSet} model={Model}",
            !settings.CursorRepoUrlPresent,
            settings.CursorAgentIdPresent,
            settings.CursorRepoUrlPresent,
            settings.CursorModel ?? "default");

        var body = BuildCreateBody(prompt);
        var created = await SendAsync(HttpMethod.Post, "v1/agents", body, cancellationToken);
        if (created is null)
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

        session.AgentId = agentId;
        logger.LogInformation("Cursor agent started, polling run until finished.");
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
            repos
        };
    }

    private async Task<string?> WaitForResultAsync(string agentId, string runId, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(settings.CursorPollSeconds, 15, 180));
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var polled = await SendAsync(
                HttpMethod.Get,
                $"v1/agents/{Uri.EscapeDataString(agentId)}/runs/{Uri.EscapeDataString(runId)}",
                null,
                cancellationToken);
            if (polled is null)
            {
                return null;
            }

            var status = ReadString(polled.Value.Body, "status") ?? "";
            if (status.Equals("FINISHED", StringComparison.OrdinalIgnoreCase))
            {
                var result = ReadString(polled.Value.Body, "result");
                logger.LogInformation("Cursor run finished, resultLength={Length}", result?.Length ?? 0);
                return string.IsNullOrWhiteSpace(result) ? null : result;
            }

            if (status.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                || status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)
                || status.Equals("EXPIRED", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning("Cursor run ended with status={Status}", status);
                return null;
            }

            await Task.Delay(2000, cancellationToken);
        }

        logger.LogWarning("Cursor run poll timed out after {Seconds}s.", settings.CursorPollSeconds);
        return null;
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
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning(
                "Cursor HTTP {Method} {Path} -> {Status} body={Body}",
                method.Method,
                relativeUrl,
                (int)response.StatusCode,
                Truncate(StripSecrets(raw)));

            if ((int)response.StatusCode == 401 || (int)response.StatusCode == 403)
            {
                logger.LogWarning("Cursor rejected the key or scope. Check the Dashboard service-account key locally; the key is not logged.");
            }

            if ((int)response.StatusCode == 400 && raw.Contains("repo", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning("Cursor asked for a repository. Set CURSOR_REPO_URL (and optional CURSOR_REPO_REF) or reuse CURSOR_AGENT_ID. Build still succeeds without them.");
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            logger.LogWarning("Cursor HTTP {Method} {Path} -> {Status} with empty body.", method.Method, relativeUrl, (int)response.StatusCode);
            return null;
        }

        return ((int)response.StatusCode, raw);
    }

    private static string? ReadString(string json, params string[] path)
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

    private static string TrimSlash(string value) => value.TrimEnd('/');

    private static string Truncate(string value) => value.Length <= 400 ? value : value[..400];

    private static string StripSecrets(string value)
    {
        var redacted = value;
        redacted = System.Text.RegularExpressions.Regex.Replace(
            redacted,
            "(?i)(bearer\\s+)[a-z0-9._\\-]+",
            "$1[redacted]");
        redacted = System.Text.RegularExpressions.Regex.Replace(
            redacted,
            "(?i)(api[_-]?key[\"']?\\s*[:=]\\s*[\"']?)[^\\\"'\\s]+",
            "$1[redacted]");
        return redacted;
    }
}
