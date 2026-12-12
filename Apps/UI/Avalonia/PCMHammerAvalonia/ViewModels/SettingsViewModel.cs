using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Services;

namespace PCMHammerAvalonia.ViewModels
{
    public partial class SettingsViewModel : ObservableObject
    {
        // Private fields
        private readonly FileDialogService _fileDialogService;
        private readonly SettingsService _settingsService;
        private readonly ILogger _logger;
        // True while the view model sets these properties itself (loading, or putting a box back), so the
        // change handlers do not run their prompts and log lines.
        private bool _suppressRuntimeChanges;

        #region Properties
        [ObservableProperty]
        public partial string BinDirectory { get; set; } = string.Empty;

        [ObservableProperty]
        public partial string LogDirectory { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool UseLogSaveAsDialog { get; set; }

        [ObservableProperty]
        public partial bool MainWindowPersistence { get; set; }

        [ObservableProperty]
        public partial bool SaveResultsLogOnExit { get; set; }

        [ObservableProperty]
        public partial bool SaveDebugLogOnExit { get; set; }

        // Advanced, this session only: these come from RuntimeSettings, apply at once and are never saved,
        // so they are cleared again on the next launch, as in WinForms.
        [ObservableProperty]
        public partial bool ForceWriteAllSectors { get; set; }

        [ObservableProperty]
        public partial bool AllowCrossFlashing { get; set; }

        // Asks the brick-risk question; set by the window, which owns the message box.
        public Func<Task<bool>>? ConfirmCrossFlashing { get; set; }
        #endregion

        // Events
        public event Action? RequestClose;
        public event Action? RequestAcceptandClose;

        #region Commands
        [RelayCommand]
        public async Task SelectBinDirectory()
        {
            string? selectedDirectory = await _fileDialogService.OpenDirectoryDialog(BinDirectory, "Select Bin Directory");

            if (string.IsNullOrWhiteSpace(selectedDirectory))
                return;

            BinDirectory = selectedDirectory;
        }

        [RelayCommand]
        public async Task SelectLogDirectory()
        {
            string? selectedDirectory = await _fileDialogService.OpenDirectoryDialog(LogDirectory, "Select Log Directory");

            if (string.IsNullOrWhiteSpace(selectedDirectory))
                return;

            LogDirectory = selectedDirectory;
        }

        [RelayCommand]
        public void Close() => RequestClose?.Invoke();

        [RelayCommand]
        public void Accept()
        {
            SaveSettings();
            RequestAcceptandClose?.Invoke();
        }
        #endregion


        public SettingsViewModel(FileDialogService fileDialogService, SettingsService settingsService, ILogger logger)
        {
            _fileDialogService = fileDialogService;
            _settingsService = settingsService;
            _logger = logger;
            InitializeSettings();
        }

        partial void OnForceWriteAllSectorsChanged(bool value)
        {
            if (_suppressRuntimeChanges)
            {
                return;
            }

            RuntimeSettings.ForceWriteAllSectors = value;
            if (value)
            {
                _logger.AddUserMessage("Force write all flash sectors enabled.");
            }
        }

        async partial void OnAllowCrossFlashingChanged(bool value)
        {
            if (_suppressRuntimeChanges)
            {
                return;
            }

            if (value)
            {
                bool accepted = ConfirmCrossFlashing != null && await ConfirmCrossFlashing();
                if (!accepted)
                {
                    // Put the box back. The flag was never set, so there is nothing else to clear.
                    _suppressRuntimeChanges = true;
                    AllowCrossFlashing = false;
                    _suppressRuntimeChanges = false;
                    return;
                }

                _logger.AddUserMessage("##########################################################");
                _logger.AddUserMessage("# User accepts risk and disabled cross flash protection. #");
                _logger.AddUserMessage("#         Incompatible files can now be written.         #");
                _logger.AddUserMessage("#       You can now brick your PCM with this tool.       #");
                _logger.AddUserMessage("#      Exit the program to restore normal operation.     #");
                _logger.AddUserMessage("##########################################################");
            }

            RuntimeSettings.AllowCrossFlashing = value;
        }

        public void InitializeSettings()
        {
            // As in WinForms, an unset log directory becomes the Documents folder.
            if (string.IsNullOrWhiteSpace(_settingsService.Settings.LogDirectory))
            {
                _settingsService.Settings.LogDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                _settingsService.SaveSettings();
            }

            BinDirectory = _settingsService.Settings.BinDirectory;
            LogDirectory = _settingsService.Settings.LogDirectory;
            UseLogSaveAsDialog = _settingsService.Settings.UseLogSaveAsDialog;
            MainWindowPersistence = _settingsService.Settings.MainWindowPersistence;
            SaveResultsLogOnExit = _settingsService.Settings.SaveResultsLogOnExit;
            SaveDebugLogOnExit = _settingsService.Settings.SaveDebugLogOnExit;

            // Per-session flags come from RuntimeSettings, not the settings file.
            _suppressRuntimeChanges = true;
            ForceWriteAllSectors = RuntimeSettings.ForceWriteAllSectors;
            AllowCrossFlashing = RuntimeSettings.AllowCrossFlashing;
            _suppressRuntimeChanges = false;
        }

        public void SaveSettings()
        {
            _settingsService.Settings.BinDirectory = BinDirectory; 
            _settingsService.Settings.LogDirectory = LogDirectory;
            _settingsService.Settings.UseLogSaveAsDialog = UseLogSaveAsDialog;
            _settingsService.Settings.MainWindowPersistence = MainWindowPersistence;
            _settingsService.Settings.SaveResultsLogOnExit = SaveResultsLogOnExit;
            _settingsService.Settings.SaveDebugLogOnExit = SaveDebugLogOnExit;
            _settingsService.SaveSettings();
        }
    }
}
