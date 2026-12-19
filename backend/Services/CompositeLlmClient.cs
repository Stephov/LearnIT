namespace LearnIT.Api.Services;

public sealed class CompositeLlmClient(
    CursorCliAgentClient cursor,
    OpenAiCompatibleLlmClient openAi,
    CursorAgentSession session,
    LlmSettings settings,
    ILogger<CompositeLlmClient> logger) : ILlmClient
{
    public bool IsConfigured => settings.AnyKeyPresent;

    public string ProviderName =>
        settings.XaiKeyPresent ? "xAI"
        : settings.CursorKeyPresent ? cursor.ProviderName
        : openAi.ProviderName;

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
                Model: settings.XaiKeyPresent ? settings.XaiModel
                    : settings.CursorKeyPresent ? cursorD.Model
                    : openAiD.Model,
                BaseUrl: settings.XaiKeyPresent ? settings.XaiBaseUrl
                    : settings.CursorKeyPresent ? cursorD.BaseUrl
                    : openAiD.BaseUrl,
                XaiApiKeyPresent: settings.XaiKeyPresent,
                LlmRoute: settings.LlmRoute);
        }
    }

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        string? fallbackWhy = null;

        if (settings.XaiKeyPresent)
        {
            logger.LogInformation(
                "LLM route: xAI HTTP first. model={Model} baseUrl={BaseUrl} timeout={Timeout}s (XaI:ApiKey present; key not logged). Cursor CLI is fallback.",
                settings.XaiModel,
                settings.XaiBaseUrl,
                settings.XaiTimeoutSeconds);

            var fromXai = await TryXaiAsync(systemPrompt, userPrompt, cancellationToken);
            if (!string.IsNullOrWhiteSpace(fromXai.Text))
            {
                logger.LogInformation("LLM path: xAI HTTP succeeded, contentLength={Length}.", fromXai.Text.Length);
                return fromXai.Text;
            }

            fallbackWhy = fromXai.FailReason ?? "empty body";
            logger.LogWarning(
                "LLM fallback: xAI HTTP failed ({Reason}). Trying Cursor Agent CLI.",
                fallbackWhy);
        }
        else
        {
            fallbackWhy = "missing XaI:ApiKey";
            logger.LogInformation("LLM route: xAI skipped ({Reason}).", fallbackWhy);
        }

        if (cursor.IsConfigured)
        {
            logger.LogInformation(
                "LLM path: Cursor Agent CLI fallback because {Reason}. CURSOR_API_KEY present, --mode ask.",
                fallbackWhy);
            var fromCursor = await cursor.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
            if (!string.IsNullOrWhiteSpace(fromCursor))
            {
                logger.LogInformation("LLM path: Cursor CLI succeeded, contentLength={Length}.", fromCursor.Length);
                return fromCursor;
            }

            fallbackWhy = "Cursor CLI returned no text";
            logger.LogWarning("Cursor CLI returned no text. CURSOR_API_KEY is present — not treating this as a missing key.");
        }

        if (openAi.IsConfigured)
        {
            logger.LogInformation("LLM path: OpenAI-compatible chat/completions after {Reason}.", fallbackWhy ?? "no xAI/Cursor text");
            return await openAi.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
        }

        logger.LogInformation(
            "LLM CompleteAsync skipped: no XaI:ApiKey, no CURSOR_API_KEY, no OPENAI_API_KEY/LEARNIT_LLM_API_KEY (last reason={Reason}).",
            fallbackWhy ?? "none");
        return null;
    }

    private async Task<(string? Text, string? FailReason)> TryXaiAsync(
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken)
    {
        var runToken = session.StartRun(cancellationToken);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(settings.XaiTimeoutSeconds));
        session.Begin(settings.XaiTimeoutSeconds, "creating");
        session.SetPhase("running", "XAI");
        try
        {
            var (text, failReason) = await openAi.CompleteChatAsync(
                "xAI",
                settings.XaiApiKey!,
                settings.XaiBaseUrl,
                settings.XaiModel,
                systemPrompt,
                userPrompt,
                includeTemperature: false,
                timeoutCts.Token);
            if (string.IsNullOrWhiteSpace(text))
            {
                session.SetPhase("error", "XAI");
                return (null, failReason ?? "empty body or HTTP error");
            }

            session.SetPhase("finished", "XAI");
            return (text, null);
        }
        catch (OperationCanceledException) when (session.WasCanceled || cancellationToken.IsCancellationRequested)
        {
            session.SetPhase("canceled", "CANCELED");
            throw new LlmCanceledException();
        }
        catch (OperationCanceledException)
        {
            session.SetPhase("timeout", "XAI");
            logger.LogWarning(
                "xAI HTTP timed out after {Seconds}s (abort and fallback to Cursor).",
                settings.XaiTimeoutSeconds);
            return (null, $"timeout after {settings.XaiTimeoutSeconds}s");
        }
        catch (HttpRequestException ex)
        {
            session.SetPhase("error", "XAI");
            logger.LogWarning(ex, "xAI HTTP request failed (secrets not logged).");
            return (null, "HTTP request failed");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            session.SetPhase("error", "XAI");
            logger.LogWarning(ex, "xAI HTTP failed (secrets not logged).");
            return (null, ex.GetType().Name);
        }
        finally
        {
            session.FinishRun();
        }
    }
}
