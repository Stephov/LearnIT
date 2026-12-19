using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LearnIT.Api.Logging;

namespace LearnIT.Api.Services;

public sealed class CursorCliAgentClient(
    LlmSettings settings,
    CursorAgentSession session,
    IHostEnvironment environment,
    ILogger<CursorCliAgentClient> logger) : ILlmClient
{
    public bool IsConfigured => settings.CursorKeyPresent;

    public string ProviderName => "Cursor Agent CLI";

    public LlmDiagnostics Diagnostics => new(
        IsConfigured: settings.CursorKeyPresent,
        ProviderName: ProviderName,
        OpenAiApiKeyPresent: settings.OpenAiApiKey is not null,
        LearnItLlmApiKeyPresent: settings.LearnItLlmApiKey is not null,
        CursorApiKeyPresent: settings.CursorKeyPresent,
        CursorAgentIdPresent: settings.CursorAgentIdPresent,
        CursorRepoUrlPresent: settings.CursorRepoUrlPresent,
        KeySourceName: settings.CursorKeyPresent ? LlmEnvironment.CursorApiKey : null,
        Model: settings.CursorModel ?? "default",
        BaseUrl: settings.CursorCliPath,
        XaiApiKeyPresent: settings.XaiKeyPresent,
        LlmRoute: settings.LlmRoute);

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            logger.LogInformation("Cursor CLI skipped: CURSOR_API_KEY is not set (user-secrets / env / Cursor:ApiKey).");
            return null;
        }

        var cliPath = settings.CursorCliPath;
        if (!File.Exists(cliPath))
        {
            logger.LogWarning("Cursor CLI not found at {Path}. Install: irm 'https://cursor.com/install?win32=true' | iex", cliPath);
            throw new InvalidOperationException($"Cursor CLI не найден: {cliPath}");
        }

        var workspace = string.IsNullOrWhiteSpace(settings.CursorCliWorkspace)
            ? Path.GetFullPath(Path.Combine(environment.ContentRootPath, ".."))
            : Path.GetFullPath(settings.CursorCliWorkspace);
        var prompt = $"""
            {systemPrompt}

            {userPrompt}

            Не создавай файлы, ветки и pull request. Не вызывай инструменты репозитория. Ответь только текстом JSON.
            """;

        session.Begin(settings.CursorPollSeconds, "creating");
        session.SetPhase("running", "CLI");
        logger.LogInformation(
            "Cursor CLI start path={Path} workspace={Workspace} mode=ask budget={Seconds}s model={Model} (CURSOR_API_KEY via env, not argv)",
            cliPath,
            workspace,
            settings.CursorPollSeconds,
            settings.CursorModel ?? "default");

        var runToken = session.StartRun(cancellationToken);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(settings.CursorPollSeconds));

        try
        {
            var (exitCode, stdout, stderr) = await RunCliAsync(cliPath, workspace, prompt, timeoutCts.Token);
            if (exitCode != 0)
            {
                logger.LogWarning(
                    "Cursor CLI exit={Code} stderr={Stderr}",
                    exitCode,
                    HttpLogSanitizer.Truncate(HttpLogSanitizer.StripSecrets(stderr)));
                session.SetPhase("error", "CLI");
                throw new InvalidOperationException($"Cursor CLI завершился с кодом {exitCode}. Смотрите консоль API.");
            }

            if (!TryParseCliResult(stdout, out var result, out var durationMs))
            {
                logger.LogWarning(
                    "Cursor CLI stdout was not JSON result (len={Length}) body={Body}",
                    stdout.Length,
                    HttpLogSanitizer.Truncate(HttpLogSanitizer.StripSecrets(stdout)));
                session.SetPhase("error", "CLI");
                return null;
            }

            var elapsed = session.ApplyCliDuration(durationMs);
            session.SetPhase("finished", "FINISHED");
            logger.LogInformation(
                "Cursor CLI finished resultLength={Length} durationMs={DurationMs} elapsed={Elapsed}s",
                result?.Length ?? 0,
                durationMs,
                elapsed);
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
        catch (OperationCanceledException) when (session.WasCanceled || cancellationToken.IsCancellationRequested)
        {
            session.SetPhase("canceled", "CANCELED");
            logger.LogInformation("Cursor CLI canceled by user elapsed={Elapsed}s.", session.FreezeElapsed());
            throw new LlmCanceledException();
        }
        catch (OperationCanceledException)
        {
            session.SetPhase("timeout", "CLI");
            var elapsed = session.FreezeElapsed();
            logger.LogWarning(
                "Cursor CLI timed out after {Seconds}s elapsed={Elapsed}s.",
                settings.CursorPollSeconds,
                elapsed);
            throw new InvalidOperationException(
                $"Cursor CLI не ответил за {settings.CursorPollSeconds} с (прошло {elapsed} с). Процесс остановлен.");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            session.SetPhase("error", "CLI");
            logger.LogWarning(ex, "Cursor CLI failed (secrets not logged).");
            return null;
        }
        finally
        {
            var snap = session.Snapshot();
            logger.LogInformation(
                "Cursor CLI CompleteAsync ended in {Elapsed}s phase={Phase} status={Status}",
                session.FreezeElapsed(),
                snap.Phase,
                snap.RunStatus ?? "");
            session.FinishRun();
        }
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(
        string cliPath,
        string workspace,
        string prompt,
        CancellationToken cancellationToken)
    {
        var psi = BuildStartInfo(cliPath, workspace, prompt);
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start())
        {
            throw new InvalidOperationException("Не удалось запустить Cursor CLI.");
        }

        await using var _ = cancellationToken.Register(() => TryKill(process));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        string stdout;
        string stderr;
        try
        {
            stdout = await stdoutTask;
            stderr = await stderrTask;
        }
        catch (OperationCanceledException)
        {
            stdout = "";
            stderr = "";
        }

        return (process.ExitCode, stdout ?? "", stderr ?? "");
    }

    private ProcessStartInfo BuildStartInfo(string cliPath, string workspace, string prompt)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            WorkingDirectory = workspace
        };
        psi.Environment["CURSOR_API_KEY"] = settings.CursorApiKey;
        psi.Environment.Remove("CURSOR_CLI_API_KEY");

        var ps1 = Path.ChangeExtension(cliPath, ".ps1");
        if (string.Equals(Path.GetExtension(cliPath), ".cmd", StringComparison.OrdinalIgnoreCase)
            && File.Exists(ps1))
        {
            psi.FileName = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32",
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            AddArgs(psi, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ps1);
        }
        else
        {
            psi.FileName = cliPath;
        }

        AddArgs(psi, "-p", "--output-format", "json", "--mode", "ask", "--trust", "--workspace", workspace);
        if (!string.IsNullOrWhiteSpace(settings.CursorModel))
        {
            AddArgs(psi, "--model", settings.CursorModel);
        }

        psi.ArgumentList.Add(prompt);
        return psi;
    }

    private static void AddArgs(ProcessStartInfo psi, params string[] args)
    {
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            /* best-effort */
        }
    }

    private static bool TryParseCliResult(string stdout, out string? result, out int? durationMs)
    {
        result = null;
        durationMs = null;
        var json = ExtractJson(stdout);
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("duration_ms", out var durationEl) && durationEl.TryGetInt32(out var ms))
            {
                durationMs = ms;
            }

            if (root.TryGetProperty("result", out var resultEl) && resultEl.ValueKind == JsonValueKind.String)
            {
                result = resultEl.GetString();
                return !string.IsNullOrWhiteSpace(result);
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string ExtractJson(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('{'))
        {
            return trimmed;
        }

        var start = trimmed.LastIndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed[start..(end + 1)];
        }

        return trimmed;
    }
}
