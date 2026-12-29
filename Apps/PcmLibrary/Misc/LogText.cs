// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace PcmHacking
{
    /// <summary>
    /// Links in log messages. A message marks a link the way Markdown does, <c>[text](address)</c>.
    /// A log view that can show links shows the text as a link to the address. Anything that ends up
    /// as plain text (the console, a saved log, the clipboard, a view that cannot show links) shows the
    /// text, then each address once, in brackets, at the end.
    /// </summary>
    /// <remarks>
    /// Only http and https addresses are links, so text that happens to look like one, or a link to
    /// anything else, stays as it is. See Docs/logging.md.
    /// </remarks>
    public static class LogText
    {
        private static readonly Regex LinkPattern = new Regex(
            @"\[([^\[\]\r\n]+)\]\((https?://[^\s()]+)\)",
            RegexOptions.CultureInvariant);

        /// <summary>The markup for one link.</summary>
        public static string Link(string text, string address) => "[" + text + "](" + address + ")";

        /// <summary>True when the message has at least one link.</summary>
        public static bool HasLinks(string message)
        {
            // Most lines have no link, and this check is far cheaper than the pattern.
            return message != null
                && message.IndexOf("](http", StringComparison.Ordinal) >= 0
                && LinkPattern.IsMatch(message);
        }

        /// <summary>
        /// The message as runs of text, each with the address it links to (null for plain text).
        /// </summary>
        public static IReadOnlyList<LogTextSpan> Parse(string message)
        {
            List<LogTextSpan> spans = new List<LogTextSpan>();
            if (string.IsNullOrEmpty(message))
            {
                return spans;
            }

            int position = 0;
            foreach (Match match in LinkPattern.Matches(message))
            {
                if (match.Index > position)
                {
                    spans.Add(new LogTextSpan(message.Substring(position, match.Index - position), null));
                }

                spans.Add(new LogTextSpan(match.Groups[1].Value, match.Groups[2].Value));
                position = match.Index + match.Length;
            }

            if (position < message.Length)
            {
                spans.Add(new LogTextSpan(message.Substring(position), null));
            }

            return spans;
        }

        /// <summary>
        /// Where the links are in the text a link-aware view shows (<see cref="ToDisplayText"/>), for a
        /// view that finds the link under the pointer itself.
        /// </summary>
        public static IReadOnlyList<LogTextLink> FindLinks(string message)
        {
            List<LogTextLink> links = new List<LogTextLink>();
            int position = 0;
            foreach (LogTextSpan span in Parse(message))
            {
                if (span.Address != null)
                {
                    links.Add(new LogTextLink(position, span.Text.Length, span.Address));
                }

                position += span.Text.Length;
            }

            return links;
        }

        /// <summary>The text a link-aware view shows: each link's text, without the address.</summary>
        public static string ToDisplayText(string message)
        {
            if (!HasLinks(message))
            {
                return message;
            }

            return LinkPattern.Replace(message, match => match.Groups[1].Value);
        }

        /// <summary>
        /// The message as plain text: each link's text, then every address once, in brackets, at the
        /// end of its line. "Buy one from [OBDXPro.com](https://obdxpro.com)" becomes
        /// "Buy one from OBDXPro.com (https://obdxpro.com)". Works on one line or a whole log.
        /// </summary>
        public static string ToPlainText(string message)
        {
            if (!HasLinks(message))
            {
                return message;
            }

            if (message.IndexOf('\n') < 0)
            {
                return LineToPlainText(message);
            }

            // A link never spans lines, so each line is done on its own and its addresses stay on it.
            string[] lines = message.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                bool carriageReturn = line.EndsWith("\r", StringComparison.Ordinal);
                string body = carriageReturn ? line.Substring(0, line.Length - 1) : line;
                lines[i] = LineToPlainText(body) + (carriageReturn ? "\r" : string.Empty);
            }

            return string.Join("\n", lines);
        }

        private static string LineToPlainText(string message)
        {
            if (!HasLinks(message))
            {
                return message;
            }

            List<string> addresses = new List<string>();
            StringBuilder text = new StringBuilder();
            foreach (LogTextSpan span in Parse(message))
            {
                text.Append(span.Text);
                if (span.Address != null && !addresses.Contains(span.Address))
                {
                    addresses.Add(span.Address);
                }
            }

            foreach (string address in addresses)
            {
                text.Append(" (").Append(address).Append(')');
            }

            return text.ToString();
        }
    }

    /// <summary>A run of log text, and the address it links to (null for plain text).</summary>
    public sealed class LogTextSpan
    {
        public LogTextSpan(string text, string? address)
        {
            this.Text = text;
            this.Address = address;
        }

        public string Text { get; }

        public string? Address { get; }
    }

    /// <summary>A link's place in the text a view shows: where it starts, how long it is, and where it goes.</summary>
    public sealed class LogTextLink
    {
        public LogTextLink(int start, int length, string address)
        {
            this.Start = start;
            this.Length = length;
            this.Address = address;
        }

        public int Start { get; }

        public int Length { get; }

        public string Address { get; }
    }
}
