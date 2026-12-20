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
        text = PreserveInlineCodeBreaks(text);
        text = NormalizeGfmTables(text);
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

    private static readonly Regex CodeOnlyLine = new(@"^\s*`([^`\n]+)`\s*$", RegexOptions.CultureInvariant);

    private static string PreserveInlineCodeBreaks(string text)
    {
        var lines = text.Split('\n');
        var output = new StringBuilder(text.Length + 32);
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

            if (!inFence && CodeOnlyLine.IsMatch(line))
            {
                var start = i;
                i++;
                while (i < lines.Length && CodeOnlyLine.IsMatch(lines[i]))
                {
                    i++;
                }

                var count = i - start;
                if (count >= 2)
                {
                    var inner = new string[count];
                    for (var k = 0; k < count; k++)
                    {
                        inner[k] = CodeOnlyLine.Match(lines[start + k]).Groups[1].Value;
                    }

                    var blob = string.Join('\n', inner);
                    var lang = blob.Contains('{') || blob.Contains(';') || blob.Contains("public ", StringComparison.Ordinal)
                        ? "csharp"
                        : "text";
                    output.AppendLine("```" + lang);
                    foreach (var item in inner)
                    {
                        output.AppendLine(item);
                    }

                    output.AppendLine("```");
                }
                else
                {
                    var next = i < lines.Length ? lines[i] : null;
                    if (!string.IsNullOrWhiteSpace(next))
                    {
                        output.AppendLine(line.TrimEnd() + "  ");
                    }
                    else
                    {
                        output.AppendLine(line);
                    }
                }

                continue;
            }

            output.AppendLine(line);
            i++;
        }

        return output.ToString();
    }

    private static readonly Regex ListPrefix = new(@"^\s*(?:[-*+]|\d+[.)])\s+", RegexOptions.CultureInvariant);
    private static readonly Regex SepCell = new(@"^\s*:?-{2,}:?\s*$", RegexOptions.CultureInvariant);

    private static string NormalizeGfmTables(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>();
        var inFence = false;
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                output.Add(line);
                i++;
                continue;
            }

            if (!inFence && TryTakeTable(lines, i, out var rows, out var next))
            {
                if (output.Count > 0 && output[^1].Trim().Length > 0)
                {
                    output.Add("");
                }

                output.AddRange(rows);
                i = next;
                if (i < lines.Length && lines[i].Trim().Length > 0)
                {
                    output.Add("");
                }

                continue;
            }

            output.Add(line);
            i++;
        }

        return string.Join('\n', output);
    }

    private static bool TryTakeTable(string[] lines, int start, out List<string> rows, out int next)
    {
        rows = [];
        next = start;
        if (!LooksLikeTableLine(StripListMarker(lines[start])))
        {
            return false;
        }

        var raw = new List<string>();
        var i = start;
        while (i < lines.Length)
        {
            var stripped = StripListMarker(lines[i]);
            if (!LooksLikeTableLine(stripped) && !IsSeparatorRow(stripped))
            {
                break;
            }

            raw.Add(stripped);
            i++;
        }

        if (raw.Count < 2)
        {
            return false;
        }

        rows = FormatGfmTable(raw);
        next = i;
        return true;
    }

    private static string StripListMarker(string line) =>
        ListPrefix.Replace(line, "", 1).Trim();

    private static bool LooksLikeTableLine(string line)
    {
        var t = line.Trim();
        if (t.Length == 0 || t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith('>'))
        {
            return false;
        }

        var pipes = 0;
        foreach (var ch in t)
        {
            if (ch == '|')
            {
                pipes++;
            }
        }

        return pipes >= 2 || IsSeparatorRow(t);
    }

    private static bool IsSeparatorRow(string line)
    {
        var t = line.Trim();
        if (!t.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        var inner = t.Trim('|');
        if (t.StartsWith('|'))
        {
            inner = t[1..];
        }

        if (inner.EndsWith('|'))
        {
            inner = inner[..^1];
        }

        var cells = inner.Split('|');
        return cells.Length > 0 && cells.All(cell => SepCell.IsMatch(cell));
    }

    private static List<string> FormatGfmTable(List<string> rawRows)
    {
        var parsed = rawRows.Select(ParseTableRow).ToList();
        var width = Math.Max(1, parsed.Max(row => row.Cells.Count));
        foreach (var row in parsed)
        {
            while (row.Cells.Count < width)
            {
                row.Cells.Add("");
            }

            if (row.Cells.Count > width)
            {
                row.Cells.RemoveRange(width, row.Cells.Count - width);
            }
        }

        var header = parsed.FirstOrDefault(row => !row.Separator) ?? parsed[0];
        var body = parsed.Where(row => !ReferenceEquals(row, header) && !row.Separator);
        string Fmt(List<string> cells) =>
            "| " + string.Join(" | ", cells.Select(cell => Regex.Replace(cell, "\\s+", " ").Trim())) + " |";
        var sep = "| " + string.Join(" | ", header.Cells.Select(_ => "---")) + " |";
        var result = new List<string> { Fmt(header.Cells), sep };
        result.AddRange(body.Select(row => Fmt(row.Cells)));
        return result;
    }

    private static TableRow ParseTableRow(string line)
    {
        var t = line.Trim();
        if (IsSeparatorRow(t))
        {
            var inner = t.Trim('|');
            return new TableRow(true, inner.Split('|').Select(cell => cell.Trim()).ToList());
        }

        var parts = t.Split('|').ToList();
        if (t.StartsWith('|'))
        {
            parts.RemoveAt(0);
        }

        if (t.EndsWith('|') && parts.Count > 0)
        {
            parts.RemoveAt(parts.Count - 1);
        }

        return new TableRow(false, parts.Select(cell => cell.Trim()).ToList());
    }

    private sealed record TableRow(bool Separator, List<string> Cells);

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
