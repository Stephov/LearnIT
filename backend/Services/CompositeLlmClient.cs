namespace LearnIT.Api.Services;

public sealed class CompositeLlmClient(
    CursorCliAgentClient cursor,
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
            logger.LogInformation(
                "LLM route: Cursor Agent CLI (CURSOR_API_KEY present, --mode ask). Cloud Agents HTTP is not used. OpenAI is not required.");
            var fromCursor = await cursor.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
            if (!string.IsNullOrWhiteSpace(fromCursor))
            {
                return fromCursor;
            }

            logger.LogWarning(
                "Cursor CLI returned no text. CURSOR_API_KEY is present — not treating this as a missing key.");
        }

        if (openAi.IsConfigured)
        {
            logger.LogInformation("LLM route: OpenAI-compatible chat/completions.");
            return await openAi.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
        }

        if (cursor.IsConfigured)
        {
            logger.LogWarning(
                "Cursor CLI returned no text and OpenAI is not configured. CURSOR_API_KEY is present.");
            return null;
        }

        logger.LogInformation(
            "LLM CompleteAsync skipped: no CURSOR_API_KEY and no OPENAI_API_KEY/LEARNIT_LLM_API_KEY.");
        return null;
    }
}
