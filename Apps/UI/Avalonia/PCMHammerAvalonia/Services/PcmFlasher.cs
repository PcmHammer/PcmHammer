using PcmHacking;
using PCMHammerAvalonia.Helpers;
using PCMHammerAvalonia.Views;
using System.IO;

namespace PCMHammerAvalonia.Services
{
    public class PcmFlasher(Vehicle vehicle, ILogger logger)
    {
        // Track the current operations state locally
        private WriteType _currentWriteType = WriteType.None;

        public Task Alert(string message, string title) => AlertPopup.ShowAsync(message, title);

        // Message first, then title: the order PcmLibrary passes them in (and the WinForms app's prompt takes them).
        // The write runs on a worker thread, so the question opens its window on the UI thread.
        public static Task<bool> PromptForYesNo(string message, string title) =>
            UiThread.RunAsync(async () =>
                await MessageBox.ShowAsync(message, title, MessageBoxButton.YesNo) == MessageBoxResult.Yes);

        public async Task<bool> WritePcmAsync(
            WriteType writeType,
            string path,
            bool useAutoPcmType = true,
            PcmType selectedPcmType = PcmType.Undefined,
            bool suppressOSIDWarning = false,
            CancellationToken cancellationToken = default
            )
        {
            using (new AwayMode())
            {
                try
                {
                    _currentWriteType = writeType;

                    if (vehicle == null)
                    {
                        logger.AddUserMessage("Error: No vehicle interface connected.");
                        return false;
                    }

                    logger.AddUserMessage(path);

                    PcmType forcedPcmType = useAutoPcmType ? PcmType.Undefined : selectedPcmType;

                    WriteManager writer = new(
                        logger,
                        vehicle,
                        writeType,
                        Alert,
                        PromptForYesNo,
                        cancellationToken
                    );

                    bool success = await writer.Write(path, forcedPcmType);
                    
                    return success;
                }
                catch (IOException exception)
                {
                    logger.AddUserMessage(exception.ToString());
                    return false;
                }
                finally
                {
                    _currentWriteType = WriteType.None;
                }
            }
        }

        // PCM Recovery write: a full write with detection skipped, as in the WinForms app.
        public async Task<bool> RecoveryWriteAsync(
            PcmPackage package,
            PcmType pcmType,
            CancellationToken cancellationToken)
        {
            using (new AwayMode())
            {
                try
                {
                    WriteManager writer = new(
                        logger,
                        vehicle,
                        WriteType.Full,
                        Alert,
                        PromptForYesNo,
                        cancellationToken
                    );

                    return await writer.RecoveryWrite(package, pcmType);
                }
                catch (IOException exception)
                {
                    logger.AddUserMessage(exception.ToString());
                    return false;
                }
            }
        }
    }
}