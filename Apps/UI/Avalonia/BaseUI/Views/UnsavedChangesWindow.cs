using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// Asked when the window is closed with edits that are not saved. The result is "save", "discard" or null (stay and keep working).
/// </summary>
public sealed class UnsavedChangesWindow : Window
{
    public UnsavedChangesWindow() : this("file.bin", "") { }

    public UnsavedChangesWindow(string fileName, string what)
    {
        Title = "Unsaved Changes";
        Width = 560; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("ShellGradientBrush").ToBinding();

        var heading = new TextBlock { Text = "UNSAVED CHANGES", FontSize = 16, FontWeight = FontWeight.ExtraBold };
        heading[!TextBlock.ForegroundProperty] = this.GetResourceObservable("AccentBrightBrush").ToBinding();
        var body = new TextBlock
        {
            Text = $"{fileName} has changes that are not saved{(string.IsNullOrWhiteSpace(what) ? "" : ": " + what)}. " +
                   "If you close now they are lost.",
            TextWrapping = TextWrapping.Wrap
        };

        var save = new Button { Content = "SAVE..." };
        var discard = new Button { Content = "CLOSE WITHOUT SAVING", Classes = { "ghost" } };
        var stay = new Button { Content = "CANCEL", Classes = { "ghost" }, IsDefault = true };
        save.Click += (_, _) => Close("save");
        discard.Click += (_, _) => Close("discard");
        stay.Click += (_, _) => Close((string?)null);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0), Children = { save, discard, stay }
        };
        Content = new Border
        {
            Margin = new Thickness(10), Padding = new Thickness(18), Classes = { "panel" },
            Child = new StackPanel { Spacing = 8, Children = { heading, body, buttons } }
        };
    }
}
