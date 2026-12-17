namespace LearnIT.Api.Services;

public sealed class CompositeLlmClient(
    CursorCloudAgentClient cursor,
    OpenAiCompatibleLlmClient openAi,
    LlmSettings settings,
    ILogger<CompositeLlmClient> logger) : ILlmClient
{
    public bool IsConfigured => settings.AnyKeyPresent;

    public string ProviderName => settings.CursorKeyPresent ? cursor.ProviderName : openAi.ProviderName;

    public LlmDiagnostics Diagnostics
    {
        get
        {
            var cursorD = cursor.Diagnostics;
            var openAiD = openAi.Diagnostics;
            return new LlmDiagnostics(
                IsConfigured: settings.AnyKeyPresent,
                ProviderName: ProviderName,
                OpenAiApiKeyPresent: openAiD.OpenAiApiKeyPresent,
                LearnItLlmApiKeyPresent: openAiD.LearnItLlmApiKeyPresent,
                CursorApiKeyPresent: cursorD.CursorApiKeyPresent,
                CursorAgentIdPresent: cursorD.CursorAgentIdPresent,
                CursorRepoUrlPresent: cursorD.CursorRepoUrlPresent,
                KeySourceName: settings.KeySourceName,
                Model: settings.CursorKeyPresent ? cursorD.Model : openAiD.Model,
                BaseUrl: settings.CursorKeyPresent ? cursorD.BaseUrl : openAiD.BaseUrl);
        }
    }

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        if (cursor.IsConfigured)
        {
            logger.LogInformation("LLM route: Cursor Cloud Agents (CURSOR_API_KEY present). OpenAI is not required.");
            var fromCursor = await cursor.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
            if (!string.IsNullOrWhiteSpace(fromCursor))
            {
                return fromCursor;
            }

            logger.LogWarning("Cursor Cloud Agents returned no text; falling back if OpenAI-compatible key exists, otherwise stub.");
        }

        if (openAi.IsConfigured)
        {
            logger.LogInformation("LLM route: OpenAI-compatible chat/completions.");
            return await openAi.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
        }

        logger.LogInformation(
            "LLM CompleteAsync skipped: no CURSOR_API_KEY and no OPENAI_API_KEY/LEARNIT_LLM_API_KEY.");
        return null;
    }
}
