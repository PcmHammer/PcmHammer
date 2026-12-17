using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;

namespace PcmHacking.UI;

/// <summary>
/// The device-picker content, factored out of <see cref="DevicePickerWindow"/> so it can be hosted
/// either in that Window (desktop) or in a ContentDialog overlay (Android single-view, which has no
/// Window). It binds to a <see cref="DevicePickerViewModel"/> supplied as its DataContext.
/// </summary>
public partial class DevicePickerView : UserControl
{
    public DevicePickerView()
    {
        InitializeComponent();
    }

    // Open the recommended interface's purchase page in the default browser. The launcher belongs to the
    // top-level, so this works in the desktop window and in the Android overlay alike.
    private async void BuyDeviceLink_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DevicePickerViewModel viewModel || string.IsNullOrEmpty(viewModel.BuyLinkUrl))
        {
            return;
        }

        try
        {
            ILauncher? launcher = TopLevel.GetTopLevel(this)?.Launcher;
            if (launcher == null || !await launcher.LaunchUriAsync(new Uri(viewModel.BuyLinkUrl)))
            {
                viewModel.StatusText = "Unable to open the purchase link.";
            }
        }
        catch (Exception exception)
        {
            viewModel.StatusText = "Unable to open the purchase link: " + exception.Message;
        }
    }
}

/// <summary>The picker as an in-page dialog, for a phone, which has no windows.</summary>
public static class DevicePickerOverlay
{
    /// <summary>True when the user pressed OK; the choice is then in <see cref="DevicePickerViewModel.Choice"/>.</summary>
    public static async Task<bool> ShowAsync(DevicePickerViewModel viewModel, TopLevel? topLevel)
    {
        FAContentDialog dialog = new()
        {
            Title = "Select Device",
            Content = new DevicePickerView { DataContext = viewModel },
        };

        bool accepted = false;
        viewModel.RequestClose += () => dialog.Hide();
        viewModel.RequestAcceptAndClose += () =>
        {
            accepted = true;
            dialog.Hide();
        };

        // Discover devices (paired Bluetooth adapters) once the dialog is up.
        _ = viewModel.InitializeAsync();

        if (topLevel != null)
        {
            await dialog.ShowAsync(topLevel);
        }
        else
        {
            await dialog.ShowAsync();
        }

        return accepted;
    }

    /// <summary>A plain message over the picker or the app, for an app with no message box of its own.</summary>
    public static async Task MessageAsync(TopLevel? topLevel, string message, string title)
    {
        FAContentDialog dialog = new()
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
        };

        if (topLevel != null)
        {
            await dialog.ShowAsync(topLevel);
        }
        else
        {
            await dialog.ShowAsync();
        }
    }
}
