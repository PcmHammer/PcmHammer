using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using PcmSuite.Base.UI.Services;

namespace PCMHammerAvalonia.Helpers;

/// <summary>
/// The Help and Credits pages, drawn the way PcmLogger draws its own: as Markdown, with ordinary controls, not a web view.
/// A web view is a native window that Android draws above everything else, which hid the slide-out menu. The pages stay the
/// HTML files WinForms uses (Apps/UI/Shared), so there is one copy of the text; they are converted when they are shown.
/// </summary>
public static class HelpPages
{
    private static bool _creditsRegistered;

    /// <summary>The Help page as Markdown.</summary>
    public static string HelpMarkdown() => SimpleHtml.ToMarkdown(Prepare(ReadHtml("help.html")));

    /// <summary>The Credits page as Markdown: the shared credits page, as PcmLogger shows it.</summary>
    public static string CreditsMarkdown()
    {
        if (!_creditsRegistered)
        {
            CreditsCatalog.Add(new CreditsPart("PCM Hammer", () => ReadHtml("credits.html")));
            _creditsRegistered = true;
        }

        return CreditsCatalog.BuildMarkdown();
    }

    private static string ReadHtml(string resourceName)
    {
        using Stream stream = AssetLoader.Open(new Uri($"avares://PCMHammerAvalonia/{resourceName}"));
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    // The converter turns headings, paragraphs, lists, bold, code and links into Markdown. The Help page also uses a few
    // things it drops: contents links that name a heading's id, horizontal rules and definition lists. Those are changed
    // to forms it keeps.
    private static string Prepare(string html)
    {
        // The Markdown view finds "#anchor" by the heading's text (lower case, other characters as hyphens), so a link
        // to "#recommended" must say "#recommended-interface".
        Dictionary<string, string> anchors = new();
        foreach (Match heading in Regex.Matches(html, @"(?is)<h[1-6]\b[^>]*?\bid\s*=\s*""([^""]+)""[^>]*>(.*?)</h[1-6]>"))
        {
            string text = Regex.Replace(heading.Groups[2].Value, @"<[^>]+>", "");
            anchors[heading.Groups[1].Value] = Regex.Replace(System.Net.WebUtility.HtmlDecode(text).Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        }

        html = Regex.Replace(html, @"(?i)href\s*=\s*""#([^""]+)""", m =>
            anchors.TryGetValue(m.Groups[1].Value, out string? slug) ? $"href=\"#{slug}\"" : m.Value);
        html = Regex.Replace(html, @"(?i)<hr\b[^>]*>", "<p>---</p>");
        html = Regex.Replace(html, @"(?is)<dt\b[^>]*>(.*?)</dt>", "<p><b>$1</b></p>");
        html = Regex.Replace(html, @"(?is)<dd\b[^>]*>(.*?)</dd>", "<p>$1</p>");
        return html;
    }
}
