namespace PcmSuite.Base.UI.Services;

/// <summary>One module's credits, kept with that module as an HTML page.</summary>
public sealed record CreditsPart(string Title, Func<string> ReadHtml);

/// <summary>
/// The credits page is one page with a section for each module's own credits, in the order they were added. The catalogue starts
/// empty: each module registers its own credits (through <see cref="Add"/>) before the window opens.
/// </summary>
public static class CreditsCatalog
{
    private static readonly List<CreditsPart> Parts = new();

    public static IReadOnlyList<CreditsPart> All => Parts;

    public static void Add(CreditsPart part, int? index = null)
    {
        if (index is { } i) Parts.Insert(Math.Clamp(i, 0, Parts.Count), part);
        else Parts.Add(part);
    }

    /// <summary>The whole page as Markdown: a heading for each module, then what that module says.</summary>
    public static string BuildMarkdown()
    {
        var text = new System.Text.StringBuilder("# Credits\n\n");
        foreach (var part in Parts)
        {
            text.Append("## ").Append(part.Title).Append("\n\n");
            try { text.Append(SimpleHtml.ToMarkdown(part.ReadHtml(), headingLevelOffset: 2)).Append("\n\n"); }
            catch (Exception ex) { text.Append("These credits could not be shown: ").Append(ex.Message).Append("\n\n"); }
        }

        return text.ToString();
    }
}
