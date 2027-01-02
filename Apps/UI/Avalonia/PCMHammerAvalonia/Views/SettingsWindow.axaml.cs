using Avalonia.Controls;
using PcmHacking;
using PCMHammerAvalonia.Services;
using PCMHammerAvalonia.ViewModels;
using PcmSuite.Base.UI.Services;

namespace PCMHammerAvalonia.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(FileDialogService fileDialogService, SettingsService settingsService, ILogger logger)
    {
        InitializeComponent();
        AppearanceHost.Content = SettingsCatalog.All.First(e => e.Order == SettingsCatalog.AppearanceOrder).Build();

        _viewModel = new SettingsViewModel(fileDialogService, settingsService, logger);
        _viewModel.ConfirmCrossFlashing = ConfirmCrossFlashingAsync;
        DataContext = _viewModel;

        _viewModel.RequestClose += () => { Close(false); };

        _viewModel.RequestAcceptandClose += () => { Close(true); };
    }

    // The same warning as WinForms, with No as the default so Enter does not accept it.
    private async Task<bool> ConfirmCrossFlashingAsync()
    {
        MessageBoxResult choice = await MessageBox.ShowAsync(
            "This setting disables cross flash protection. It allows you to brick your pcm with an incompatible file. For advanced recovery and developer use only. Continue?",
            "Brick Risk",
            MessageBoxButton.YesNo,
            this,
            defaultToNo: true);

        return choice == MessageBoxResult.Yes;
    }

    // Default parameterless constructor required for Avalonia XAML Previewer
    public SettingsWindow()
    {
        InitializeComponent();
        _viewModel = null!;
    }
}