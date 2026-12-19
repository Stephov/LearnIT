using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LearnIT.Api.Logging;

namespace LearnIT.Api.Services;

public sealed class OpenAiCompatibleLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly ILogger<OpenAiCompatibleLlmClient> _logger;
    private readonly LlmSettings _settings;

    public OpenAiCompatibleLlmClient(
        HttpClient http,
        LlmSettings settings,
        ILogger<OpenAiCompatibleLlmClient> logger)
    {
        _http = http;
        _logger = logger;
        _settings = settings;
    }

    public bool IsConfigured => _settings.OpenAiCompatibleKeyPresent;

    public string ProviderName => "OpenAI-compatible";

    public LlmDiagnostics Diagnostics => new(
        IsConfigured: IsConfigured,
        ProviderName: ProviderName,
        OpenAiApiKeyPresent: !string.IsNullOrWhiteSpace(_settings.OpenAiApiKey),
        LearnItLlmApiKeyPresent: !string.IsNullOrWhiteSpace(_settings.LearnItLlmApiKey),
        CursorApiKeyPresent: _settings.CursorKeyPresent,
        CursorAgentIdPresent: _settings.CursorAgentIdPresent,
        CursorRepoUrlPresent: _settings.CursorRepoUrlPresent,
        KeySourceName: !string.IsNullOrWhiteSpace(_settings.OpenAiApiKey)
            ? LlmEnvironment.OpenAiApiKey
            : !string.IsNullOrWhiteSpace(_settings.LearnItLlmApiKey)
                ? LlmEnvironment.LearnItLlmApiKey
                : null,
        Model: _settings.OpenAiModel,
        BaseUrl: TrimSlash(_settings.OpenAiBaseUrl ?? "https://api.openai.com/v1"),
        XaiApiKeyPresent: _settings.XaiKeyPresent,
        LlmRoute: _settings.LlmRoute);

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        var apiKey = FirstNonEmpty(_settings.OpenAiApiKey, _settings.LearnItLlmApiKey);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogInformation("OpenAI-compatible CompleteAsync skipped: no OPENAI_API_KEY or LEARNIT_LLM_API_KEY.");
            return null;
        }

        var baseUrl = TrimSlash(_settings.OpenAiBaseUrl ?? "https://api.openai.com/v1");
        var (text, _) = await CompleteChatAsync(
            "OpenAI-compatible",
            apiKey,
            baseUrl,
            _settings.OpenAiModel,
            systemPrompt,
            userPrompt,
            includeTemperature: true,
            cancellationToken);
        return text;
    }

    public async Task<(string? Text, string? FailReason)> CompleteChatAsync(
        string providerName,
        string apiKey,
        string baseUrl,
        string model,
        string systemPrompt,
        string userPrompt,
        bool includeTemperature,
        CancellationToken cancellationToken)
    {
        var url = TrimSlash(baseUrl) + "/chat/completions";
        _logger.LogInformation(
            "{Provider} request: POST {Url} model={Model}",
            providerName,
            url,
            model);

        object payload = includeTemperature
            ? new
            {
                model,
                temperature = 0.4,
                messages = new object[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                }
            }
            : new
            {
                model,
                messages = new object[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                }
            };

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            _logger.LogWarning(
                "{Provider} request failed: HTTP {Status} body={Body}",
                providerName,
                status,
                HttpLogSanitizer.Truncate(HttpLogSanitizer.StripSecrets(body)));
            return (null, $"HTTP {status}");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            _logger.LogWarning("{Provider} response body was empty.", providerName);
            return (null, "empty body");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            _logger.LogWarning("{Provider} response was not JSON.", providerName);
            return (null, "invalid JSON");
        }

        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                _logger.LogWarning("{Provider} response had no choices.", providerName);
                return (null, "no choices");
            }

            var message = choices[0].GetProperty("message");
            var text = ReadMessageContent(message);
            _logger.LogInformation("{Provider} request succeeded, contentLength={Length}", providerName, text?.Length ?? 0);
            return string.IsNullOrWhiteSpace(text) ? (null, "empty content") : (text, null);
        }
    }

    private static string? ReadMessageContent(JsonElement message)
    {
        if (message.TryGetProperty("content", out var contentEl))
        {
            if (contentEl.ValueKind == JsonValueKind.String)
            {
                return contentEl.GetString();
            }

            if (contentEl.ValueKind == JsonValueKind.Array)
            {
                var parts = new StringBuilder();
                foreach (var part in contentEl.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String)
                    {
                        parts.Append(part.GetString());
                    }
                    else if (part.TryGetProperty("text", out var textEl))
                    {
                        parts.Append(textEl.GetString());
                    }
                }

                var joined = parts.ToString();
                if (!string.IsNullOrWhiteSpace(joined))
                {
                    return joined;
                }
            }
        }

        if (message.TryGetProperty("reasoning_content", out var reasoning)
            && reasoning.ValueKind == JsonValueKind.String)
        {
            return reasoning.GetString();
        }

        return null;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string TrimSlash(string value) => value.TrimEnd('/');
}
