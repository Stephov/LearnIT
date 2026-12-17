using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LearnIT.Api.Services;

public sealed class OpenAiCompatibleLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly ILogger<OpenAiCompatibleLlmClient> _logger;
    private readonly LlmSettings _settings;
    private readonly string? _apiKey;

    public OpenAiCompatibleLlmClient(
        HttpClient http,
        LlmSettings settings,
        ILogger<OpenAiCompatibleLlmClient> logger)
    {
        _http = http;
        _logger = logger;
        _settings = settings;
        _apiKey = FirstNonEmpty(settings.OpenAiApiKey, settings.LearnItLlmApiKey);

        var baseUrl = settings.OpenAiBaseUrl ?? "https://api.openai.com/v1";
        _http.BaseAddress = new Uri(TrimSlash(baseUrl) + "/");
        if (!string.IsNullOrWhiteSpace(_apiKey))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);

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
        BaseUrl: TrimSlash(_settings.OpenAiBaseUrl ?? "https://api.openai.com/v1"));

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            _logger.LogInformation("OpenAI-compatible CompleteAsync skipped: no OPENAI_API_KEY or LEARNIT_LLM_API_KEY.");
            return null;
        }

        _logger.LogInformation("OpenAI-compatible request: POST chat/completions model={Model}", _settings.OpenAiModel);

        var payload = new
        {
            model = _settings.OpenAiModel,
            temperature = 0.4,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("chat/completions", content, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "OpenAI-compatible request failed: HTTP {Status} body={Body}",
                (int)response.StatusCode,
                Truncate(body));
            return null;
        }

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
        {
            _logger.LogWarning("OpenAI-compatible response had no choices.");
            return null;
        }

        var message = choices[0].GetProperty("message");
        var text = message.TryGetProperty("content", out var contentEl) ? contentEl.GetString() : null;
        _logger.LogInformation("OpenAI-compatible request succeeded, contentLength={Length}", text?.Length ?? 0);
        return text;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string TrimSlash(string value) => value.TrimEnd('/');

    private static string Truncate(string value) =>
        value.Length <= 400 ? value : value[..400];
}
