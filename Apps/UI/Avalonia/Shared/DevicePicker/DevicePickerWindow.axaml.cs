using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PcmHacking.UI;

/// <summary>The picker in its own window, for the desktop. Closes with true when the user pressed OK.</summary>
public partial class DevicePickerWindow : Window
{
    private readonly DevicePickerViewModel? _viewModel;

    public DevicePickerWindow(DevicePickerViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        DataContext = viewModel;

        viewModel.RequestClose += () => Close(false);
        viewModel.RequestAcceptAndClose += () => Close(true);

        Loaded += DevicePicker_Loaded;
    }

    // Default constructor for XAML Previewer
    public DevicePickerWindow()
    {
        InitializeComponent();
    }

    // The same window is built into PcmHammer and PcmLogger, so it takes the icon of the window that opened it
    // instead of naming one app's asset.
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Owner is Window owner)
        {
            Icon = owner.Icon;
        }
    }

    private async void DevicePicker_Loaded(object? sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            try
            {
                await _viewModel.InitializeAsync();
            }
            catch (Exception ex)
            {
                _viewModel.StatusText = $"Device discovery failed: {ex.Message}";
            }
        }
    }
}
