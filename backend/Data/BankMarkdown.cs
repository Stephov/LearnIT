using System.Text;
using System.Text.RegularExpressions;

namespace LearnIT.Api.Data;

public static class BankMarkdown
{
    private static readonly Regex FenceOpen = new(
        "```(?:c#|csharp|cs)\\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CsharpLine = new(
        @"^\s*(public |private |internal |protected |static |sealed |abstract |partial |async |override |virtual |readonly |required |class |interface |struct |record |enum |namespace |using [A-Za-z_]|void |int |string |bool |var |return |new |await |Console\.|Task<|IEnumerable|IQueryable|[{}])",
        RegexOptions.CultureInvariant);

    public static string Normalize(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return markdown ?? "";
        }

        var text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        text = FenceOpen.Replace(text, "```csharp");
        text = WrapUnfencedCsharp(text);
        var fences = Regex.Matches(text, "```").Count;
        if (fences % 2 == 1)
        {
            text += "\n```\n";
        }

        return text.Trim() + "\n";
    }

    private static string WrapUnfencedCsharp(string text)
    {
        var lines = text.Split('\n');
        var output = new StringBuilder(text.Length + 64);
        var inFence = false;
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                output.AppendLine(line);
                i++;
                continue;
            }

            if (!inFence && LooksLikeCsharp(line))
            {
                var end = i;
                var brace = 0;
                var sawCode = false;
                while (end < lines.Length)
                {
                    var cur = lines[end];
                    if (cur.TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        break;
                    }

                    if (LooksLikeCsharp(cur) || (sawCode && string.IsNullOrWhiteSpace(cur)))
                    {
                        sawCode = sawCode || LooksLikeCsharp(cur);
                        brace += CountChar(cur, '{') - CountChar(cur, '}');
                        end++;
                        if (sawCode && brace <= 0 && !string.IsNullOrWhiteSpace(cur) && end > i + 1)
                        {
                            break;
                        }

                        continue;
                    }

                    break;
                }

                if (end - i >= 2)
                {
                    output.AppendLine("```csharp");
                    for (var k = i; k < end; k++)
                    {
                        output.AppendLine(lines[k]);
                    }

                    output.AppendLine("```");
                    i = end;
                    continue;
                }
            }

            output.AppendLine(line);
            i++;
        }

        return output.ToString();
    }

    private static bool LooksLikeCsharp(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        return CsharpLine.IsMatch(line);
    }

    private static int CountChar(string text, char c)
    {
        var n = 0;
        foreach (var ch in text)
        {
            if (ch == c)
            {
                n++;
            }
        }

        return n;
    }
}
