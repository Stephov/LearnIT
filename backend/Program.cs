using LearnIT.Api.Data;
using LearnIT.Api.Endpoints;
using LearnIT.Api.Logging;
using LearnIT.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var dataDir = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDir);
var dbPath = Path.Combine(dataDir, "learnit.db");

var llmSettings = LlmSettings.From(builder.Configuration);
builder.Services.AddSingleton(llmSettings);
builder.Services.AddSingleton<CursorAgentSession>();

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddTransient<OutboundHttpLoggingHandler>();
builder.Services.AddSingleton<CursorCliAgentClient>();
builder.Services.AddHttpClient<OpenAiCompatibleLlmClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(Math.Max(llmSettings.XaiTimeoutSeconds + 10, 70));
}).AddHttpMessageHandler<OutboundHttpLoggingHandler>();
builder.Services.AddScoped<ILlmClient, CompositeLlmClient>();
builder.Services.AddScoped<InterviewService>();

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>()
    ?? ["http://localhost:5173"];

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod());
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    await SchemaUpgrades.ApplyAsync(db);
    await SeedData.EnsureSeededAsync(db, app.Environment.ContentRootPath);

    var llm = scope.ServiceProvider.GetRequiredService<ILlmClient>();
    var d = llm.Diagnostics;
    app.Logger.LogInformation(
        "LLM startup: route={Route} configured={Configured} provider={Provider} XaI:ApiKey={Xai} CURSOR_API_KEY={Cursor} OPENAI_API_KEY={OpenAi} LEARNIT_LLM_API_KEY={LearnIt} keySource={KeySource} model={Model} xaiBaseUrl={XaiBase} xaiTimeout={XaiTimeout}s cliPath={CliPath} cursorTimeout={Timeout}s (key values are not logged)",
        d.LlmRoute,
        d.IsConfigured,
        d.ProviderName,
        d.XaiApiKeyPresent ? "present" : "absent",
        d.CursorApiKeyPresent ? "present" : "absent",
        d.OpenAiApiKeyPresent ? "present" : "absent",
        d.LearnItLlmApiKeyPresent ? "present" : "absent",
        d.KeySourceName ?? "none",
        d.Model,
        llmSettings.XaiBaseUrl,
        llmSettings.XaiTimeoutSeconds,
        llmSettings.CursorCliPath,
        llmSettings.CursorPollSeconds);
}

app.UseMiddleware<RequestLoggingMiddleware>();
app.UseCors();

var webRoot = app.Environment.WebRootPath;
var spaIndex = string.IsNullOrEmpty(webRoot) ? "" : Path.Combine(webRoot, "index.html");
var serveSpa = File.Exists(spaIndex);
if (serveSpa)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.MapInterviewEndpoints();
app.MapGet("/api/health", (ILlmClient llm) =>
{
    var d = llm.Diagnostics;
    return Results.Ok(new
    {
        ok = true,
        llmConfigured = d.IsConfigured,
        llmProvider = d.ProviderName,
        llmKeyPresent = d.IsConfigured,
        llmKeySource = d.KeySourceName,
        openAiApiKeyPresent = d.OpenAiApiKeyPresent,
        learnItLlmApiKeyPresent = d.LearnItLlmApiKeyPresent,
        cursorApiKeyPresent = d.CursorApiKeyPresent,
        xaiApiKeyPresent = d.XaiApiKeyPresent,
        cursorAgentIdPresent = d.CursorAgentIdPresent,
        cursorRepoUrlPresent = d.CursorRepoUrlPresent,
        cursorPollSeconds = llmSettings.CursorPollSeconds,
        xaiTimeoutSeconds = llmSettings.XaiTimeoutSeconds,
        llmRoute = d.LlmRoute,
        cursorCliPath = llmSettings.CursorCliPath,
        model = d.Model,
        baseUrl = d.BaseUrl,
        xaiBaseUrl = llmSettings.XaiBaseUrl,
        xaiModel = llmSettings.XaiModel
    });
});

if (serveSpa)
{
    app.MapFallbackToFile("index.html");
}

app.Run();
