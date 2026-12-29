// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace PcmHacking.UnoUI.Utilities
{
    /// <summary>
    /// Shows log text with links in a TextBlock. Bind the log to <see cref="TextProperty"/> instead of
    /// the block's Text: text with links (<c>[text](address)</c>, see <see cref="LogText"/>) is shown as
    /// runs and hyperlinks that open the address; any other text is set as the block's Text.
    /// </summary>
    public static class LogLinks
    {
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.RegisterAttached(
                "Text",
                typeof(string),
                typeof(LogLinks),
                new PropertyMetadata(null, OnTextChanged));

        public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

        public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

        private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock block)
            {
                return;
            }

            string text = e.NewValue as string ?? string.Empty;
            if (!LogText.HasLinks(text))
            {
                block.Text = text;
                return;
            }

            block.Inlines.Clear();
            foreach (LogTextSpan span in LogText.Parse(text))
            {
                if (span.Address == null || !Uri.TryCreate(span.Address, UriKind.Absolute, out Uri? address))
                {
                    block.Inlines.Add(new Run { Text = span.Text });
                    continue;
                }

                Hyperlink link = new Hyperlink { NavigateUri = address };
                link.Inlines.Add(new Run { Text = span.Text });
                block.Inlines.Add(link);
            }
        }
    }
}
