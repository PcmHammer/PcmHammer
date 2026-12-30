using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Metadata;
using PcmSuite.Base.UI.Services;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// The Settings page every PcmSuite program shows, built from sections: the ones a screen declares inside it in XAML, the Base's
/// own (the device, the look) and the ones modules add through <see cref="SettingsCatalog"/>, in order.
/// </summary>
public class SettingsPage : ScrollViewer
{
    private bool _built;

    /// <summary>The sections a screen declares itself.</summary>
    [Content]
    public Avalonia.Controls.Controls Sections { get; } = new();

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_built) return;
        _built = true;

        var all = new List<SettingsSection>();
        foreach (var control in Sections.OfType<SettingsSection>()) all.Add(control);
        foreach (var entry in SettingsCatalog.All)
        {
            var section = new SettingsSection { Title = entry.Title, Order = entry.Order, Child = entry.Build() };
            all.Add(section);
        }

        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(4), MaxWidth = 660, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var section in all.OrderBy(s => s.Order)) panel.Children.Add(section);
        Content = panel;
    }
}
