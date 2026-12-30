// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace PcmHacking.UI;

/// <summary>
/// Shows log text with links in a TextBlock or SelectableTextBlock. Bind the log to
/// <see cref="TextProperty"/> instead of the block's Text: text with links (<c>[text](address)</c>, see
/// <see cref="LogText"/>) is shown as runs with the link text underlined, and a click on a link opens
/// its address; any other text is set as the block's Text. Avalonia has no hyperlink inline, so the
/// block finds the link under the pointer itself.
/// </summary>
/// <remarks>
/// The block shows the links' text without the addresses, so a search over what the block shows
/// uses <see cref="GetShownText"/>, and a copy or save of the whole log uses
/// <see cref="LogText.ToPlainText"/>, which keeps the addresses.
/// </remarks>
public static class LogLinks
{
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Text", typeof(LogLinks));

    // The links in what the block shows, kept for the pointer handlers. Empty when there are none.
    private static readonly AttachedProperty<IReadOnlyList<LogTextLink>> LinksProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, IReadOnlyList<LogTextLink>>("Links", typeof(LogLinks), Array.Empty<LogTextLink>());

    // The link pressed on, so a click opens it only when the button comes up on the same link.
    private static readonly AttachedProperty<string?> PressedLinkProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("PressedLink", typeof(LogLinks));

    // True once the pointer handlers are on the block.
    private static readonly AttachedProperty<bool> HandlersAttachedProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, bool>("HandlersAttached", typeof(LogLinks));

    private static readonly IBrush LinkBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));

    private static readonly Cursor HandCursor = new Cursor(StandardCursorType.Hand);

    static LogLinks()
    {
        TextProperty.Changed.AddClassHandler<TextBlock>(OnTextChanged);
    }

    public static string? GetText(TextBlock block) => block.GetValue(TextProperty);

    public static void SetText(TextBlock block, string? value) => block.SetValue(TextProperty, value);

    /// <summary>What the block shows: the log with each link's text and no address.</summary>
    public static string GetShownText(TextBlock block) => LogText.ToDisplayText(GetText(block) ?? string.Empty);

    private static void OnTextChanged(TextBlock block, AvaloniaPropertyChangedEventArgs change)
    {
        string text = change.GetNewValue<string?>() ?? string.Empty;
        bool hadLinks = block.GetValue(LinksProperty).Count > 0;

        if (!LogText.HasLinks(text))
        {
            if (hadLinks)
            {
                block.Inlines?.Clear();
                block.SetValue(LinksProperty, Array.Empty<LogTextLink>());
                block.ClearValue(InputElement.CursorProperty);
            }

            block.Text = text;
            return;
        }

        if (!hadLinks)
        {
            // Once per block: the handlers stay, and do nothing while the block has no links.
            Attach(block);
        }

        block.Text = null;
        InlineCollection inlines = block.Inlines ??= new InlineCollection();
        inlines.Clear();
        foreach (LogTextSpan span in LogText.Parse(text))
        {
            if (span.Address == null)
            {
                inlines.Add(new Run(span.Text));
            }
            else
            {
                Underline link = new Underline { Foreground = LinkBrush };
                link.Inlines.Add(new Run(span.Text));
                inlines.Add(link);
            }
        }

        block.SetValue(LinksProperty, LogText.FindLinks(text));
    }

    private static void Attach(TextBlock block)
    {
        if (block.GetValue(HandlersAttachedProperty))
        {
            return;
        }

        block.SetValue(HandlersAttachedProperty, true);

        // The press is seen on the way down, before SelectableTextBlock handles it to start a
        // selection; the release and moves are seen even when it has handled them.
        block.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        block.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        block.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is TextBlock block)
        {
            block.SetValue(PressedLinkProperty, e.GetCurrentPoint(block).Properties.IsLeftButtonPressed ? LinkAt(block, e) : null);
        }
    }

    private static void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not TextBlock block)
        {
            return;
        }

        string? pressed = block.GetValue(PressedLinkProperty);
        block.SetValue(PressedLinkProperty, null);
        if (pressed == null || LinkAt(block, e) != pressed)
        {
            return;
        }

        // A drag across the link selects text rather than opening it.
        if (block is SelectableTextBlock selectable && selectable.SelectionStart != selectable.SelectionEnd)
        {
            return;
        }

        Open(block, pressed);
    }

    private static void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not TextBlock block || block.GetValue(LinksProperty).Count == 0)
        {
            return;
        }

        if (LinkAt(block, e) != null)
        {
            block.Cursor = HandCursor;
        }
        else
        {
            block.ClearValue(InputElement.CursorProperty);
        }
    }

    // The address of the link under the pointer, or null.
    private static string? LinkAt(TextBlock block, PointerEventArgs e)
    {
        IReadOnlyList<LogTextLink> links = block.GetValue(LinksProperty);
        if (links.Count == 0)
        {
            return null;
        }

        // The text is drawn inside the padding, as SelectableTextBlock's own hit test assumes.
        Point point = e.GetPosition(block) - new Point(block.Padding.Left, block.Padding.Top);
        var hit = block.TextLayout.HitTestPoint(point);
        if (!hit.IsInside)
        {
            return null;
        }

        int position = hit.TextPosition;
        foreach (LogTextLink link in links)
        {
            if (position >= link.Start && position < link.Start + link.Length)
            {
                return link.Address;
            }
        }

        return null;
    }

    private static async void Open(TextBlock block, string address)
    {
        try
        {
            TopLevel? top = TopLevel.GetTopLevel(block);
            if (top != null && Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
            {
                await top.Launcher.LaunchUriAsync(uri);
            }
        }
        catch (Exception)
        {
            // No browser to open it with. The address is in the copied and saved text.
        }
    }
}
