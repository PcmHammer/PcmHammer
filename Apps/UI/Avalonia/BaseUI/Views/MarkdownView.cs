using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Button = Avalonia.Controls.Button;
using FontFamily = Avalonia.Media.FontFamily;
using TextWrapping = Avalonia.Media.TextWrapping;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// Shows a small subset of Markdown with ordinary Avalonia controls: headings (# to ####), paragraphs, bullet and numbered
/// lists, pipe tables, block quotes (&gt;), horizontal rules (---), and in text **bold**, `code` and [links](#heading).
/// It is used for the Help tab and is deliberately not a web view: a web view is a native window that is drawn on top of
/// everything else, which hides the slide-out menu and dialogs while it is on screen.
/// A link to "#some-heading" scrolls to that heading (the heading's text, lower case, with other characters as hyphens).
/// </summary>
public sealed class MarkdownView : UserControl
{
    private static readonly Regex InlinePattern = new(@"(\*\*.+?\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))", RegexOptions.Compiled);
    private static readonly Regex ListItemPattern = new(@"^\s*(?:[-*]|\d+\.)\s+(.*)$", RegexOptions.Compiled);
    private static readonly IBrush FallbackLine = new SolidColorBrush(Color.Parse("#66808080"));
    private static readonly FontFamily MonoFont = new("Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace");

    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly StackPanel _panel = new() { Spacing = 8, Margin = new Thickness(16, 8, 16, 32) };
    private readonly Dictionary<string, Control> _anchors = new();
    private string? _source;
    private bool _renderedDark;

    public MarkdownView()
    {
        _scroll.Content = _panel;
        this.Content = _scroll;
        this.ActualThemeVariantChanged += (_, _) => this.RenderAgainIfThemeChanged();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.RenderAgainIfThemeChanged();
    }

    // The links and rules are drawn in colours chosen for the theme at the time. A page that is drawn before it is on
    // screen (the Android Flasher does this) can guess wrong, so draw it again, in place, once the real theme is known.
    private void RenderAgainIfThemeChanged()
    {
        if (_source != null && PcmSuite.Base.UI.Services.ThemeSettings.IsDark(CurrentVariant) != _renderedDark)
        {
            Vector offset = _scroll.Offset;
            this.Render(_source);
            _scroll.Offset = offset;
        }
    }

    /// <summary>Replace what is shown with the given Markdown.</summary>
    public void Render(string markdown)
    {
        _source = markdown;
        _renderedDark = PcmSuite.Base.UI.Services.ThemeSettings.IsDark(CurrentVariant);
        _panel.Children.Clear();
        _anchors.Clear();

        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            Match heading = Regex.Match(line, @"^(#{1,4})\s+(.*)$");
            if (heading.Success)
            {
                this.AddHeading(heading.Groups[1].Length, heading.Groups[2].Value.Trim());
                i++;
            }
            else if (Regex.IsMatch(line, @"^-{3,}\s*$"))
            {
                _panel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 6),
                    Background = this.LineBrush(),
                });
                i++;
            }
            else if (line.StartsWith('>'))
            {
                List<string> quoted = new();
                while (i < lines.Length && lines[i].StartsWith('>'))
                {
                    quoted.Add(lines[i].TrimStart('>').Trim());
                    i++;
                }

                this.AddQuote(string.Join(" ", quoted));
            }
            else if (line.TrimStart().StartsWith('|') && i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^\s*\|[\s:|-]+\|\s*$"))
            {
                List<string> rows = new() { line };
                i += 2;
                while (i < lines.Length && lines[i].TrimStart().StartsWith('|'))
                {
                    rows.Add(lines[i]);
                    i++;
                }

                this.AddTable(rows);
            }
            else if (ListItemPattern.IsMatch(line))
            {
                List<string> items = new();
                bool numbered = char.IsDigit(line.TrimStart()[0]);
                while (i < lines.Length)
                {
                    Match item = ListItemPattern.Match(lines[i]);
                    if (item.Success)
                    {
                        items.Add(item.Groups[1].Value.Trim());
                    }
                    else if (lines[i].StartsWith("  ") && items.Count > 0 && !string.IsNullOrWhiteSpace(lines[i]))
                    {
                        items[^1] += " " + lines[i].Trim();   // an indented continuation of the previous item
                    }
                    else
                    {
                        break;
                    }

                    i++;
                }

                this.AddList(items, numbered);
            }
            else
            {
                List<string> paragraph = new();
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && !this.StartsBlock(lines[i]))
                {
                    paragraph.Add(lines[i].Trim());
                    i++;
                }

                _panel.Children.Add(this.Text(string.Join(" ", paragraph), 14));
            }
        }
    }

    private bool StartsBlock(string line) =>
        Regex.IsMatch(line, @"^#{1,4}\s") || line.StartsWith('>') || line.TrimStart().StartsWith('|') || ListItemPattern.IsMatch(line)
        || Regex.IsMatch(line, @"^-{3,}\s*$");

    private static string Slug(string text) =>
        Regex.Replace(text.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');

    // A page is drawn before it is placed in a window, and until then the control has no theme of its own: use the app's.
    private ThemeVariant CurrentVariant =>
        TopLevel.GetTopLevel(this) != null ? this.ActualThemeVariant : Avalonia.Application.Current?.ActualThemeVariant ?? ThemeVariant.Default;

    private IBrush LineBrush() =>
        this.TryFindResource("SystemControlBackgroundBaseMediumLowBrush", CurrentVariant, out object? brush) && brush is IBrush b
            ? b
            : FallbackLine;

    private void AddHeading(int level, string text)
    {
        double size = level switch { 1 => 26, 2 => 21, 3 => 18, _ => 15 };
        TextBlock block = this.Text(text, size, bold: true);
        block.Margin = new Thickness(0, level == 1 ? 4 : 14, 0, 0);
        _panel.Children.Add(block);
        _anchors[Slug(text)] = block;
    }

    private void AddQuote(string text)
    {
        Border bar = new() { Width = 4, Background = this.LineBrush(), Margin = new Thickness(0, 0, 12, 0) };
        Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(4, 4) };
        grid.Children.Add(bar);
        TextBlock body = this.Text(text, 14);
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        _panel.Children.Add(grid);
    }

    private void AddList(List<string> items, bool numbered)
    {
        StackPanel list = new() { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        for (int n = 0; n < items.Count; n++)
        {
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("28,*") };
            TextBlock marker = this.Text(numbered ? (n + 1) + "." : "•", 14);
            marker.HorizontalAlignment = HorizontalAlignment.Right;
            marker.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(marker);
            TextBlock body = this.Text(items[n], 14);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            list.Children.Add(row);
        }

        _panel.Children.Add(list);
    }

    private void AddTable(List<string> rows)
    {
        List<string[]> cells = new();
        foreach (string row in rows)
        {
            string trimmed = row.Trim().Trim('|');
            string[] parts = trimmed.Split('|');
            for (int p = 0; p < parts.Length; p++)
            {
                parts[p] = parts[p].Trim();
            }

            cells.Add(parts);
        }

        int columns = cells[0].Length;
        Grid grid = new();
        for (int c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }

        for (int r = 0; r < cells.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < columns; c++)
            {
                string cell = c < cells[r].Length ? cells[r][c] : string.Empty;
                TextBlock text = this.Text(cell, 13, bold: r == 0);
                Border box = new()
                {
                    BorderBrush = this.LineBrush(),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(7, 4),
                    Child = text,
                };
                Grid.SetRow(box, r);
                Grid.SetColumn(box, c);
                grid.Children.Add(box);
            }
        }

        _panel.Children.Add(grid);
    }

    /// <summary>A wrapped block of text with **bold**, `code` and [link](#anchor) spans.</summary>
    private TextBlock Text(string markdown, double size, bool bold = false)
    {
        TextBlock block = new() { FontSize = size, TextWrapping = TextWrapping.Wrap };
        if (bold)
        {
            block.FontWeight = FontWeight.Bold;
        }

        int last = 0;
        foreach (Match match in InlinePattern.Matches(markdown))
        {
            if (match.Index > last)
            {
                block.Inlines!.Add(new Run(markdown.Substring(last, match.Index - last)));
            }

            string token = match.Value;
            if (token.StartsWith("**"))
            {
                block.Inlines!.Add(new Run(token.Substring(2, token.Length - 4)) { FontWeight = FontWeight.Bold });
            }
            else if (token.StartsWith('`'))
            {
                block.Inlines!.Add(new Run(token.Substring(1, token.Length - 2)) { FontFamily = MonoFont, FontSize = size - 1 });
            }
            else
            {
                int split = token.IndexOf("](", StringComparison.Ordinal);
                string label = token.Substring(1, split - 1);
                string target = token.Substring(split + 2, token.Length - split - 3);
                block.Inlines!.Add(this.Link(label, target, size));
            }

            last = match.Index + match.Length;
        }

        if (last < markdown.Length)
        {
            block.Inlines!.Add(new Run(markdown.Substring(last)));
        }

        return block;
    }

    private InlineUIContainer Link(string label, string target, double size)
    {
        bool dark = PcmSuite.Base.UI.Services.ThemeSettings.IsDark(CurrentVariant);
        Button button = new()
        {
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Bottom,
            Content = new TextBlock
            {
                Text = label,
                FontSize = size,
                TextDecorations = TextDecorations.Underline,
                Foreground = new SolidColorBrush(Color.Parse(dark ? "#6CB0FF" : "#0B66C3")),
            },
        };
        button.Click += (_, _) =>
        {
            if (target.StartsWith('#') && _anchors.TryGetValue(target.Substring(1), out Control? heading))
            {
                this.ScrollTo(heading);
            }
            else if (Uri.TryCreate(target, UriKind.Absolute, out Uri? address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
            {
                // An address on the web opens in the browser (the credits page links to people's sites).
                _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(address);
            }
        };
        return new InlineUIContainer(button);
    }

    private void ScrollTo(Control heading)
    {
        Point? position = heading.TranslatePoint(new Point(0, 0), _panel);
        if (position != null)
        {
            _scroll.Offset = new Vector(0, Math.Max(0, position.Value.Y - 4));
        }
    }
}
