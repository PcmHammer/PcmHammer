using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using PcmSuite.Base.UI.Services;

namespace PcmSuite.Base.UI.Views;

/// <summary>The Base's own Settings sections: the device and the look.</summary>
internal static class SettingsSections
{
    /// <summary>The chosen device and a button for the Device Connection dialog. The screen's data context supplies both (<see cref="IDeviceSettingsHost"/>).</summary>
    public static Control BuildDevice()
    {
        var summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        summary.Bind(TextBlock.TextProperty, new Binding(nameof(IDeviceSettingsHost.DeviceSummary)));
        var button = new Button { Content = "Device Connection...", MinWidth = 170 };
        button.Bind(Button.CommandProperty, new Binding(nameof(IDeviceSettingsHost.ShowDeviceConnectionCommand)));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(button);
        row.Children.Add(summary);
        return row;
    }

    /// <summary>The theme: System follows the operating system, or Dark or Light.</summary>
    public static Control BuildAppearance()
    {
        var box = new ComboBox { Width = 160 };
        box.ItemsSource = new[] { ThemeSettings.FollowSystem, ThemeSettings.Dark, ThemeSettings.Light };
        box.SelectedItem = ThemeSettings.Load();
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is not string theme) return;
            ThemeSettings.Save(theme);
            ThemeSettings.Apply(theme);
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(new TextBlock { Text = "Theme", VerticalAlignment = VerticalAlignment.Center, MinWidth = 44 });
        row.Children.Add(box);

        // The style: Ignition is the original look; Classic is the plain look of the PCM Hammer and PCM Logger apps.
        var styleBox = new ComboBox { Width = 160, ItemsSource = ThemeSettings.Styles, SelectedItem = ThemeSettings.LoadStyle() };
        styleBox.SelectionChanged += (_, _) =>
        {
            if (styleBox.SelectedItem is not string style) return;
            ThemeSettings.SaveStyle(style);
            ThemeSettings.Apply(ThemeSettings.Load(), style);
        };
        var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        styleRow.Children.Add(new TextBlock { Text = "Style", VerticalAlignment = VerticalAlignment.Center, MinWidth = 44 });
        styleRow.Children.Add(styleBox);

        var note = new TextBlock { Text = "System follows your operating system's light or dark setting. Ignition is the original orange and cyan look; Classic is the plain look of the PCM Hammer and PCM Logger apps.", FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        if (Avalonia.Application.Current?.TryFindResource("SubtleTextBrush", out var brush) == true && brush is Avalonia.Media.IBrush subtle)
            note.Foreground = subtle;

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(row);
        stack.Children.Add(styleRow);
        stack.Children.Add(note);
        return stack;
    }
}
