using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PcmHacking;
using PCMHammerAvalonia.ViewModels;
using PCMHammerAvalonia.Views;
using PCMHammerAvalonia.Views.DialogBoxes;
using Application = Avalonia.Application;

namespace PCMHammerAvalonia.Services
{
    public class PcmReader(Vehicle vehicle, ILogger logger)
    {
        public Task Alert(string message, string title) => AlertPopup.ShowAsync(message, title);

        // Message first, then title: the order PcmLibrary passes them in (and the WinForms app's prompt takes them).
        public static async Task<bool> PromptForYesNo(string message, string title)
        {
            bool userResult = false;
            var result = await MessageBox.ShowAsync(message, title, MessageBoxButton.YesNo);
            userResult = (result == MessageBoxResult.Yes);
            return userResult;
        }

        // These fallbacks map to ReadManager expectations if it encounters complex/deep OS query scenarios
        private Task<string> DummyPromptForFile() => Task.FromResult(string.Empty);

        // The question WinForms asks when the PCM will not report its operating system ID.
        private static async Task<PcmType> PromptForPcmType()
        {
            string prompt = "The PCM could not be identified automatically." + Environment.NewLine +
                "Select the PCM type to continue:";
#if ANDROID
            var picker = new PcmSelectViewModel(prompt);
            picker.SelectedPCMType = picker.PCMTypes[0];
            var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
            {
                Title = "Select PCM Type",
                Content = new PcmTypeSelectView { DataContext = picker },
            };

            bool accepted = false;
            picker.RequestClose += () => dialog.Hide();
            picker.RequestAcceptandClose += () =>
            {
                accepted = true;
                dialog.Hide();
            };

            TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
            if (topLevel != null)
                await dialog.ShowAsync(topLevel);
            else
                await dialog.ShowAsync();

            return accepted ? picker.SelectedPCMType : PcmType.Undefined;
#else
            Window? owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (owner == null)
                return PcmType.Undefined;

            var dialog = new PcmTypeSelectDialogBox(prompt);
            return await dialog.ShowDialog<bool?>(owner) == true ? dialog.SelectedPCMType : PcmType.Undefined;
#endif
        }

        public async Task<bool> ReadPcmAsync(
            string path,
            bool useAutoPcmType = true,
            PcmType selectedPcmType = PcmType.Undefined,
            CancellationToken cancellationToken = default
        ){
            using (new AwayMode())
            {
                try
                {
                    if (vehicle == null)
                    {
                        logger.AddUserMessage("Error: No vehicle interface connected.");
                        return false;
                    }

                    logger.AddUserMessage($"Reading to: {path}");

                    PcmType forcedPcmType = useAutoPcmType ? PcmType.Undefined : selectedPcmType;

                    // Updated for Avalonia UI Thread Dispatching
                    ReadManager reader = new(
                        logger,
                        vehicle,
                        async (action) =>
                        {
                            // Wait for any question the action asks, not just for it to start.
                            if (Dispatcher.UIThread.CheckAccess())
                            {
                                await AsyncVoidWaiter.RunAsync(action);
                            }
                            else
                            {
                                await Dispatcher.UIThread.InvokeAsync(() => AsyncVoidWaiter.RunAsync(action));
                            }
                        },
                        DummyPromptForFile!,
                        PromptForPcmType,
                        Alert,
                        PromptForYesNo,
                        cancellationToken);

                    bool success = await reader.Read(path, forcedPcmType);
                    return success;
                }
                catch (Exception exception)
                {
                    logger.AddUserMessage($"Read failed: {exception.Message}");
                    return false;
                }
            }
        }
    }
}