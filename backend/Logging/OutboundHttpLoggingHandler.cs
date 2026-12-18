using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;

namespace LearnIT.Api.Logging;

public sealed class OutboundHttpLoggingHandler(ILogger<OutboundHttpLoggingHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var method = request.Method.Method;
        var url = SanitizeUrl(request.RequestUri);
        var requestBody = "";
        if (request.Content is not null)
        {
            var requestBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var requestType = request.Content.Headers.ContentType;
            requestBody = Encoding.UTF8.GetString(requestBytes);
            request.Content = new ByteArrayContent(requestBytes);
            if (requestType is not null)
            {
                request.Content.Headers.ContentType = requestType;
            }
        }

        logger.LogInformation(
            "HTTP out {Method} {Url} body={Body}",
            method,
            url,
            HttpLogSanitizer.Truncate(HttpLogSanitizer.StripSecrets(requestBody)));

        var started = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("HTTP out {Method} {Url} canceled/timed out after {ElapsedMs}ms", method, url, started.ElapsedMilliseconds);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "HTTP out {Method} {Url} failed after {ElapsedMs}ms (secrets not logged)", method, url, started.ElapsedMilliseconds);
            throw;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var mediaType = response.Content.Headers.ContentType;
        response.Content = new ByteArrayContent(bytes);
        if (mediaType is not null)
        {
            response.Content.Headers.ContentType = mediaType;
        }
        else
        {
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        var responseBody = Encoding.UTF8.GetString(bytes);
        logger.LogInformation(
            "HTTP in {Method} {Url} -> {Status} in {ElapsedMs}ms body={Body}",
            method,
            url,
            (int)response.StatusCode,
            started.ElapsedMilliseconds,
            HttpLogSanitizer.Truncate(HttpLogSanitizer.StripSecrets(responseBody)));

        return response;
    }

    private static string SanitizeUrl(Uri? uri)
    {
        if (uri is null)
        {
            return "";
        }

        return string.IsNullOrEmpty(uri.Query) ? uri.GetLeftPart(UriPartial.Path) : uri.GetLeftPart(UriPartial.Path) + "?[query-redacted]";
    }
}
