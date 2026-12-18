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
builder.Services.AddHttpClient<CursorCloudAgentClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(45);
    client.BaseAddress = new Uri(llmSettings.CursorBaseUrl.TrimEnd('/') + "/");
}).AddHttpMessageHandler<OutboundHttpLoggingHandler>();
builder.Services.AddHttpClient<OpenAiCompatibleLlmClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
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
        "LLM startup: configured={Configured} provider={Provider} CURSOR_API_KEY={Cursor} CURSOR_AGENT_ID={AgentId} CURSOR_REPO_URL={Repo} OPENAI_API_KEY={OpenAi} LEARNIT_LLM_API_KEY={LearnIt} keySource={KeySource} model={Model} baseUrl={BaseUrl} (key values are not logged)",
        d.IsConfigured,
        d.ProviderName,
        d.CursorApiKeyPresent ? "present" : "absent",
        d.CursorAgentIdPresent ? "present" : "absent",
        d.CursorRepoUrlPresent ? "present" : "absent",
        d.OpenAiApiKeyPresent ? "present" : "absent",
        d.LearnItLlmApiKeyPresent ? "present" : "absent",
        d.KeySourceName ?? "none",
        d.Model,
        d.BaseUrl);
}

app.UseMiddleware<RequestLoggingMiddleware>();
app.UseCors();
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
        cursorAgentIdPresent = d.CursorAgentIdPresent,
        cursorRepoUrlPresent = d.CursorRepoUrlPresent,
        cursorPollSeconds = llmSettings.CursorPollSeconds,
        model = d.Model
    });
});

app.Run();
