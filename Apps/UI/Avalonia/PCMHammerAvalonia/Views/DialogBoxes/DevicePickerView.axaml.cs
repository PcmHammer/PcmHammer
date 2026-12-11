using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PCMHammerAvalonia.ViewModels;

namespace PCMHammerAvalonia.Views.DialogBoxes;

/// <summary>
/// The device-picker content, factored out of <see cref="DevicePickerDialogBox"/> so it can be hosted
/// either in that Window (desktop) or in a ContentDialog overlay (Android single-view, which has no
/// Window). It binds to a <see cref="ViewModels.DevicePickerViewModel"/> supplied as its DataContext.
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
