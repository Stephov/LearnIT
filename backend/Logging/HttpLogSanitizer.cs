using System.Text.RegularExpressions;

namespace LearnIT.Api.Logging;

public static class HttpLogSanitizer
{
    private const int MaxBody = 500;

    public static string Truncate(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var trimmed = value.ReplaceLineEndings(" ");
        return trimmed.Length <= MaxBody ? trimmed : trimmed[..MaxBody] + "…";
    }

    public static string StripSecrets(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var redacted = value;
        redacted = Regex.Replace(redacted, "(?i)(bearer\\s+)\\S+", "$1[redacted]");
        redacted = Regex.Replace(redacted, "(?i)(authorization[\"']?\\s*[:=]\\s*[\"']?)[^\\\"'\\s]+", "$1[redacted]");
        redacted = Regex.Replace(redacted, "(?i)(api[_-]?key[\"']?\\s*[:=]\\s*[\"']?)[^\\\"'\\s]+", "$1[redacted]");
        redacted = Regex.Replace(redacted, "crsr_[A-Za-z0-9]+", "crsr_[redacted]");
        redacted = Regex.Replace(redacted, "sk-[A-Za-z0-9]+", "sk-[redacted]");
        redacted = Regex.Replace(redacted, "(?i)xai-[A-Za-z0-9._-]+", "xai-[redacted]");
        return redacted;
    }
}
