using System;
using System.Collections.Generic;

namespace PCMHammerAvalonia.Helpers;

/// <summary>
/// Finds the lines of a log that contain a search term, as the WinForms log search does: case-insensitive, one
/// match per line (the first occurrence in that line), in the order they appear.
/// </summary>
public static class LogSearch
{
    public readonly record struct Match(int Start, int Length);

    public static List<Match> FindLines(string? text, string? term)
    {
        List<Match> matches = [];
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term))
        {
            return matches;
        }

        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }

            // Look only inside this line (the \r of a \r\n ending is not part of what the user sees).
            int found = text.IndexOf(term, lineStart, lineEnd - lineStart, StringComparison.OrdinalIgnoreCase);
            if (found >= 0)
            {
                matches.Add(new Match(found, term.Length));
            }

            lineStart = lineEnd + 1;
        }

        return matches;
    }
}
