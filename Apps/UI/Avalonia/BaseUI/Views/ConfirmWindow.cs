using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PcmSuite.Base.UI.Views;

/// <summary>A plain question with a yes button and a cancel button. The result is true for yes.</summary>
public sealed class ConfirmWindow : Window
{
    public ConfirmWindow() : this("Confirm", "Are you sure?", "YES") { }

    public ConfirmWindow(string title, string message, string yesLabel)
    {
        Title = title;
        Width = 560; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("ShellGradientBrush").ToBinding();

        var heading = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 16, FontWeight = FontWeight.ExtraBold };
        heading[!TextBlock.ForegroundProperty] = this.GetResourceObservable("AccentBrightBrush").ToBinding();
        var body = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        var yes = new Button { Content = yesLabel };
        var no = new Button { Content = "NOT NOW", Classes = { "ghost" }, IsDefault = true };
        yes.Click += (_, _) => Close(true);
        no.Click += (_, _) => Close(false);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0), Children = { yes, no }
        };
        Content = new Border
        {
            Margin = new Thickness(10), Padding = new Thickness(18), Classes = { "panel" },
            Child = new StackPanel { Spacing = 8, Children = { heading, body, buttons } }
        };
    }
}
