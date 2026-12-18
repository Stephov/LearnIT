using System.Diagnostics;
using LearnIT.Api.Services;

namespace LearnIT.Api.Logging;

public sealed class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
{
    public async Task Invoke(HttpContext context)
    {
        var started = Stopwatch.StartNew();
        var path = context.Request.Path.Value ?? "/";
        var method = context.Request.Method;
        var settings = context.RequestServices.GetService<LlmSettings>();
        var keyPresent = settings?.AnyKeyPresent ?? false;
        var keySource = settings?.KeySourceName ?? "none";
        try
        {
            await next(context);
            started.Stop();
            logger.LogInformation(
                "HTTP api {Method} {Path}{Query} -> {Status} in {ElapsedMs}ms llmKeyPresent={LlmKeyPresent} keySource={KeySource}",
                method,
                path,
                context.Request.QueryString.HasValue ? context.Request.QueryString.Value : "",
                context.Response.StatusCode,
                started.ElapsedMilliseconds,
                keyPresent,
                keySource);
        }
        catch (Exception ex)
        {
            started.Stop();
            logger.LogError(
                ex,
                "HTTP {Method} {Path} failed after {ElapsedMs}ms llmKeyPresent={LlmKeyPresent}",
                method,
                path,
                started.ElapsedMilliseconds,
                keyPresent);
            throw;
        }
    }
}
