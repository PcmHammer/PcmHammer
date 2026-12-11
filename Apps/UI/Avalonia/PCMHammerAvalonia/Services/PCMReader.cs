using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PcmHacking;
using PCMHammerAvalonia.Helpers;
using PCMHammerAvalonia.ViewModels;
using PCMHammerAvalonia.Views;
using PCMHammerAvalonia.Views.DialogBoxes;
using Application = Avalonia.Application;

namespace PCMHammerAvalonia.Services
{
    public class PcmReader(Vehicle vehicle, ILogger logger, FileDialogService fileDialogService)
    {
        public Task Alert(string message, string title) => AlertPopup.ShowAsync(message, title);

        // Message first, then title: the order PcmLibrary passes them in (and the WinForms app's prompt takes them).
        // The read runs on a worker thread; AskYesNoAsync opens the question on the UI thread.
        public static Task<bool> PromptForYesNo(string message, string title) =>
            AlertPopup.AskYesNoAsync(message, title);

        // Asked when the finished read could not be saved. Null (cancelled) gives the file up.
        private async Task<string?> PromptForFilePath()
        {
            string? path = await UiThread.RunAsync(fileDialogService.SaveBinFileDialog);
            if (path != null)
            {
                logger.AddUserMessage("Will save to " + path);
            }

            return path;
        }

        // The question WinForms asks when the PCM will not report its operating system ID.
        private static Task<PcmType> PromptForPcmType() => UiThread.RunAsync(ShowPcmTypePrompt);

        private static async Task<PcmType> ShowPcmTypePrompt()
        {
            string prompt = "The PCM could not be identified automatically." + Environment.NewLine +
                "Select the PCM type to continue:";
            return await ChoosePcmTypeAsync(prompt, includeAuto: false) ?? PcmType.Undefined;
        }

        // Asks which PCM type to use. Null means the question was cancelled. With includeAuto the first choice is
        // "Auto (Query OSID)", which comes back as PcmType.Undefined, so a cancelled question and Auto stay apart.
        public static async Task<PcmType?> ChoosePcmTypeAsync(string prompt, bool includeAuto)
        {
#if ANDROID
            var picker = new PcmSelectViewModel(prompt, includeAuto);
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

            return accepted ? picker.SelectedPCMType : null;
#else
            Window? owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (owner == null)
                return null;

            var dialog = new PcmTypeSelectDialogBox(prompt, includeAuto);
            return await dialog.ShowDialog<bool?>(owner) == true ? dialog.SelectedPCMType : null;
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
                        PromptForFilePath,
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

        // PCM Recovery read. The user names the type, because a PCM in its boot loader cannot report it.
        public async Task<bool> RecoveryReadAsync(
            string path,
            PcmType pcmType,
            Func<Task<string?>> promptForFilePath,
            CancellationToken cancellationToken)
        {
            using (new AwayMode())
            {
                try
                {
                    ReadManager reader = new(
                        logger,
                        vehicle,
                        // Wait for any question the action asks, not just for it to start.
                        async (action) => await Dispatcher.UIThread.InvokeAsync(() => AsyncVoidWaiter.RunAsync(action)),
                        () => UiThread.RunAsync(promptForFilePath),
                        () => Task.FromResult(PcmType.Undefined),
                        Alert,
                        PromptForYesNo,
                        cancellationToken);

                    PcmPackage? package = await reader.RecoveryRead(pcmType);
                    if (package == null)
                    {
                        return false;
                    }

                    string? target = path;
                    while (target != null)
                    {
                        try
                        {
                            logger.AddUserMessage("Saving contents to " + target);
                            PackageStore.Save(target, package);
                            return true;
                        }
                        catch (PackageException exception)
                        {
                            logger.AddUserMessage("Unable to save file: " + exception.Message);
                            logger.AddDebugMessage(exception.ToString());
                            target = await promptForFilePath();
                        }
                    }

                    // The read worked; the user just chose not to keep the file.
                    logger.AddUserMessage("Save canceled.");
                    return true;
                }
                catch (Exception exception)
                {
                    logger.AddUserMessage($"Recovery read failed: {exception.Message}");
                    return false;
                }
            }
        }
    }
}