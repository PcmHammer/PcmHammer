using System;
using System.IO;
using Avalonia.Platform;
using PcmSuite.Base.UI.Services;

namespace PCMLoggerAvalonia.Controls;

/// <summary>The Credits page as Markdown: the shared credits page, for the desktop window and the phone.</summary>
public static class CreditsPage
{
    private static bool _registered;

    public static string Markdown()
    {
        if (!_registered)
        {
            CreditsCatalog.Add(new CreditsPart("PCM Hammer", ReadHtml));
            _registered = true;
        }

        return CreditsCatalog.BuildMarkdown();
    }

    private static string ReadHtml()
    {
        using Stream stream = AssetLoader.Open(new Uri("avares://PCMLoggerAvalonia/credits.html"));
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
