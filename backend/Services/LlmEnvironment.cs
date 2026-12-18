namespace LearnIT.Api.Services;

public static class LlmEnvironment
{
    public const string OpenAiApiKey = "OPENAI_API_KEY";
    public const string LearnItLlmApiKey = "LEARNIT_LLM_API_KEY";
    public const string CursorApiKey = "CURSOR_API_KEY";
    public const string CursorAgentId = "CURSOR_AGENT_ID";
    public const string CursorRepoUrl = "CURSOR_REPO_URL";
    public const string CursorRepoRef = "CURSOR_REPO_REF";
    public const string CursorModel = "CURSOR_MODEL";
    public const string CursorApiBaseUrl = "CURSOR_API_BASE_URL";

    public static string? ReadNonEmpty(IConfiguration configuration, params string[] keys)
    {
        foreach (var key in keys)
        {
            var fromEnv = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrWhiteSpace(fromEnv))
            {
                return fromEnv.Trim();
            }

            var fromConfig = configuration[key];
            if (!string.IsNullOrWhiteSpace(fromConfig))
            {
                return fromConfig.Trim();
            }
        }

        return null;
    }

    public static bool IsPresent(IConfiguration configuration, string name) =>
        !string.IsNullOrWhiteSpace(ReadNonEmpty(configuration, name));
}

public sealed class LlmSettings
{
    public required string? CursorApiKey { get; init; }
    public required string? OpenAiApiKey { get; init; }
    public required string? LearnItLlmApiKey { get; init; }
    public required string? CursorAgentId { get; init; }
    public required string? CursorRepoUrl { get; init; }
    public required string? CursorRepoRef { get; init; }
    public required string? CursorModel { get; init; }
    public required string CursorBaseUrl { get; init; }
    public required string? OpenAiBaseUrl { get; init; }
    public required string OpenAiModel { get; init; }
    public required int CursorPollSeconds { get; init; }
    public required string CursorCliPath { get; init; }
    public required string? CursorCliWorkspace { get; init; }

    public bool CursorKeyPresent => !string.IsNullOrWhiteSpace(CursorApiKey);
    public bool OpenAiCompatibleKeyPresent =>
        !string.IsNullOrWhiteSpace(OpenAiApiKey) || !string.IsNullOrWhiteSpace(LearnItLlmApiKey);
    public bool AnyKeyPresent => CursorKeyPresent || OpenAiCompatibleKeyPresent;
    public bool CursorAgentIdPresent => !string.IsNullOrWhiteSpace(CursorAgentId);
    public bool CursorRepoUrlPresent => !string.IsNullOrWhiteSpace(CursorRepoUrl);

    public string? KeySourceName =>
        CursorKeyPresent ? LlmEnvironment.CursorApiKey
        : !string.IsNullOrWhiteSpace(OpenAiApiKey) ? LlmEnvironment.OpenAiApiKey
        : !string.IsNullOrWhiteSpace(LearnItLlmApiKey) ? LlmEnvironment.LearnItLlmApiKey
        : null;

    public static LlmSettings From(IConfiguration configuration)
    {
        var cursorKey = First(
            Environment.GetEnvironmentVariable(LlmEnvironment.CursorApiKey),
            configuration["Cursor:ApiKey"],
            configuration[LlmEnvironment.CursorApiKey]);

        return new LlmSettings
        {
            CursorApiKey = cursorKey,
            OpenAiApiKey = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.OpenAiApiKey),
                configuration[LlmEnvironment.OpenAiApiKey]),
            LearnItLlmApiKey = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.LearnItLlmApiKey),
                configuration[LlmEnvironment.LearnItLlmApiKey]),
            CursorAgentId = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.CursorAgentId),
                configuration["Cursor:AgentId"],
                configuration[LlmEnvironment.CursorAgentId]),
            CursorRepoUrl = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.CursorRepoUrl),
                configuration["Cursor:RepoUrl"],
                configuration[LlmEnvironment.CursorRepoUrl]),
            CursorRepoRef = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.CursorRepoRef),
                configuration["Cursor:StartingRef"],
                configuration[LlmEnvironment.CursorRepoRef]) ?? "master",
            CursorModel = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.CursorModel),
                configuration["Cursor:Model"],
                configuration[LlmEnvironment.CursorModel]),
            CursorBaseUrl = First(
                Environment.GetEnvironmentVariable(LlmEnvironment.CursorApiBaseUrl),
                configuration["Cursor:BaseUrl"],
                configuration[LlmEnvironment.CursorApiBaseUrl]) ?? "https://api.cursor.com",
            OpenAiBaseUrl = First(
                Environment.GetEnvironmentVariable("OPENAI_BASE_URL"),
                Environment.GetEnvironmentVariable("LEARNIT_LLM_BASE_URL"),
                configuration["Llm:BaseUrl"]),
            OpenAiModel = First(
                Environment.GetEnvironmentVariable("OPENAI_MODEL"),
                Environment.GetEnvironmentVariable("LEARNIT_LLM_MODEL"),
                configuration["Llm:Model"]) ?? "gpt-4o-mini",
            CursorPollSeconds = ReadPollSeconds(configuration),
            CursorCliPath = First(
                Environment.GetEnvironmentVariable("CURSOR_CLI_PATH"),
                configuration["Cursor:CliPath"])
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "cursor-agent",
                    "cursor-agent.cmd"),
            CursorCliWorkspace = First(
                Environment.GetEnvironmentVariable("CURSOR_CLI_WORKSPACE"),
                configuration["Cursor:CliWorkspace"])
        };
    }

    private static int ReadPollSeconds(IConfiguration configuration)
    {
        var raw = First(
            Environment.GetEnvironmentVariable("CURSOR_POLL_SECONDS"),
            configuration["Cursor:PollSeconds"]);
        if (!int.TryParse(raw, out var poll))
        {
            poll = 18000;
        }

        return Math.Clamp(poll, 45, 86400);
    }

    private static string? First(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}

public sealed record LlmDiagnostics(
    bool IsConfigured,
    string ProviderName,
    bool OpenAiApiKeyPresent,
    bool LearnItLlmApiKeyPresent,
    bool CursorApiKeyPresent,
    bool CursorAgentIdPresent,
    bool CursorRepoUrlPresent,
    string? KeySourceName,
    string Model,
    string BaseUrl);
