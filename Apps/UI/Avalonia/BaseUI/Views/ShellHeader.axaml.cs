using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PcmSuite.Base.UI.Services;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// The brand strip at the top of every PcmSuite program. The Base owns it: the logo, the program name and kind (from
/// <see cref="AppIdentity"/>), dragging the window, and the minimize, maximize and close buttons. A program fills two slots: the
/// middle (what is open, the vehicle) and the right (the connection status and the Connect button).
/// </summary>
public partial class ShellHeader : UserControl
{
    /// <summary>What the middle of the strip shows.</summary>
    public static readonly StyledProperty<object?> CenterContentProperty =
        AvaloniaProperty.Register<ShellHeader, object?>(nameof(CenterContent));

    /// <summary>What the right of the strip shows, before the window buttons.</summary>
    public static readonly StyledProperty<object?> RightContentProperty =
        AvaloniaProperty.Register<ShellHeader, object?>(nameof(RightContent));

    /// <summary>The program's logo, drawn at the left of the strip. Unset, the strip shows the PCM Hammer logo.</summary>
    public static readonly StyledProperty<Avalonia.Media.IImage?> LogoProperty =
        AvaloniaProperty.Register<ShellHeader, Avalonia.Media.IImage?>(nameof(Logo));

    public ShellHeader() => InitializeComponent();

    public Avalonia.Media.IImage? Logo
    {
        get => GetValue(LogoProperty);
        set => SetValue(LogoProperty, value);
    }

    public object? CenterContent
    {
        get => GetValue(CenterContentProperty);
        set => SetValue(CenterContentProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.FindControl<TextBlock>("NameText")!.Text = AppIdentity.Name;
        this.FindControl<TextBlock>("SubtitleText")!.Text = AppIdentity.Subtitle;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CenterContentProperty) this.FindControl<ContentControl>("CenterHost")!.Content = change.NewValue;
        else if (change.Property == LogoProperty && change.NewValue is Avalonia.Media.IImage logo) this.FindControl<Image>("LogoImage")!.Source = logo;
        else if (change.Property == RightContentProperty) this.FindControl<ContentControl>("RightHost")!.Content = change.NewValue;
    }

    private Window? Host => TopLevel.GetTopLevel(this) as Window;

    private void Bar_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Button || Host is not { } window) return;
        if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) window.BeginMoveDrag(e);
    }

    private void Bar_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Button) return;
        ToggleMaximize();
    }

    private void Minimize_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Host is { } window) window.WindowState = WindowState.Minimized;
    }

    private void Maximize_OnClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_OnClick(object? sender, RoutedEventArgs e) => Host?.Close();

    private void ToggleMaximize()
    {
        if (Host is { } window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
}
