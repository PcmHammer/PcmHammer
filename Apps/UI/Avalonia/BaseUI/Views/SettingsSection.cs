using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// One box on the Settings page: a small heading over what belongs to it. Declare it in a screen's XAML inside a
/// <see cref="SettingsPage"/> (put the content inside), or add one from code through <see cref="Services.SettingsCatalog"/>.
/// Set IsVisible on the section to hide the whole box.
/// </summary>
public class SettingsSection : Border
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<SettingsSection, string>(nameof(Title), string.Empty);

    private bool _built;

    public SettingsSection() => Classes.Add("card");

    /// <summary>Keeps the stock Border look and its card style.</summary>
    protected override Type StyleKeyOverride => typeof(Border);

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The order on the page: lower first. The Base's own sections use 10 and 20; modules use 100 and up.</summary>
    public int Order { get; set; } = 100;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_built) return;
        _built = true;

        // Put the heading above the content that was declared inside the box.
        var content = Child;
        Child = null;
        var heading = new TextBlock { Text = Title.ToUpperInvariant(), HorizontalAlignment = HorizontalAlignment.Left };
        heading.Classes.Add("micro-label");
        if (this.TryFindResource("CyanBrightBrush", ActualThemeVariant, out var brush) && brush is Avalonia.Media.IBrush cyan)
            heading.Foreground = cyan;
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(heading);
        if (content is not null) stack.Children.Add(content);
        Child = stack;
    }
}
