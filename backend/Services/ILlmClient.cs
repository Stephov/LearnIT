namespace LearnIT.Api.Services;

public interface ILlmClient
{
    bool IsConfigured { get; }
    string ProviderName { get; }
    LlmDiagnostics Diagnostics { get; }
    Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default);
}

public sealed class LlmCanceledException() : InvalidOperationException("Генерация прервана.");
