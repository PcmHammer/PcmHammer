using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PcmSuite.Base.UI.Services;

/// <summary>
/// Turns the simple HTML pages the modules ship their credits in (headings, paragraphs, bold, links, lists) into the small
/// Markdown the Help and Credits windows draw. Each module keeps its page in its own HTML; nothing is copied.
/// </summary>
public static class SimpleHtml
{
    public static string ToMarkdown(string html, int headingLevelOffset = 0)
    {
        string text = Regex.Replace(html, @"(?is)<(head|script|style)\b.*?</\1>", "");
        text = Regex.Replace(text, @"(?is)<!--.*?-->", "");
        text = Regex.Replace(text, @"(?is)<a\b[^>]*?href\s*=\s*""([^""]*)""[^>]*>(.*?)</a>", m => $"[{Inline(m.Groups[2].Value)}]({m.Groups[1].Value})");
        text = Regex.Replace(text, @"(?is)<(b|strong)\b[^>]*>(.*?)</\1>", m => m.Groups[2].Value.Contains("](") ? m.Groups[2].Value.Trim() : $"**{m.Groups[2].Value.Trim()}**");   // the Markdown view does not draw a link inside bold
        text = Regex.Replace(text, @"(?is)<code\b[^>]*>(.*?)</code>", m => $"`{m.Groups[1].Value}`");
        text = Regex.Replace(text, @"(?is)<h([1-6])\b[^>]*>(.*?)</h\1>", m =>
            "\n\n" + new string('#', Math.Min(4, int.Parse(m.Groups[1].Value) + headingLevelOffset)) + " " + Inline(m.Groups[2].Value) + "\n\n");
        text = Regex.Replace(text, @"(?is)<li\b[^>]*>(.*?)</li>", m => "\n- " + Inline(m.Groups[1].Value) + "\n");
        text = Regex.Replace(text, @"(?is)</?(p|div|ul|ol|body|html|br)\b[^>]*>", "\n\n");
        text = Regex.Replace(text, @"<[^>]+>", "");
        text = WebUtility.HtmlDecode(text);

        var sb = new StringBuilder();
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = Regex.Replace(line.Trim(), @"\s+", " ");
            if (trimmed.Length == 0)
            {
                if (sb.Length > 0 && !sb.ToString().EndsWith("\n\n")) sb.Append('\n');
                continue;
            }

            sb.Append(trimmed).Append('\n');
        }

        return Regex.Replace(sb.ToString(), @"\n{3,}", "\n\n").Trim();
    }

    private static string Inline(string html) => Regex.Replace(html, @"\s+", " ").Trim();
}
