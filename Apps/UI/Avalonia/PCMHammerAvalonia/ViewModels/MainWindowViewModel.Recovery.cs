using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Views;
using PCMHammerAvalonia.Views.DialogBoxes;
using Application = Avalonia.Application;

namespace PCMHammerAvalonia.ViewModels;

// Tools > PCM Recovery: for a PCM held in its boot loader, which cannot be detected. Desktop only.
public partial class MainWindowViewModel
{
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task RecoveryRead()
    {
        if (Vehicle == null || PcmReader == null || IsOperationRunning)
            return;

        PcmType? pcmType = await PromptForRecoveryPcmTypeAsync();
        if (pcmType == null)
            return;

        string? path = await _fileDialogService.SaveBinFileDialog();
        if (string.IsNullOrWhiteSpace(path))
        {
            _logger.AddUserMessage("Read operation canceled by user (no file selected).");
            return;
        }

        await RunRecoveryAsync("Recovery read", token =>
            PcmReader!.RecoveryReadAsync(path, pcmType.Value, _fileDialogService.SaveBinFileDialog, token));
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task RecoveryWrite()
    {
        if (Vehicle == null || PcmFlasher == null || IsOperationRunning)
            return;

        string? path = await _fileDialogService.OpenBinFileDialog();
        if (string.IsNullOrWhiteSpace(path))
        {
            _logger.AddUserMessage("Recovery write canceled by user.");
            return;
        }

        PcmPackage package;
        try
        {
            package = PackageStore.Load(path);
        }
        catch (PackageException exception)
        {
            _logger.AddUserMessage("Unable to load file: " + exception.Message);
            await MessageBox.ShowAsync(exception.Message, "PCM Recovery");
            return;
        }

        PcmType? pcmType = await PromptForRecoveryPcmTypeAsync();
        if (pcmType == null)
            return;

        // Recovery skips every detection cross-check, so confirm the file and type first.
        string confirmation =
            "Recovery write to a " + pcmType.Value + " PCM." + Environment.NewLine + Environment.NewLine +
            "File: " + Path.GetFileName(path) + Environment.NewLine + Environment.NewLine +
            "The PCM will NOT be detected or verified first. Write this file now?";

        if (await MessageBox.ShowAsync(confirmation, "Confirm recovery write", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        {
            _logger.AddUserMessage("Recovery write canceled by user.");
            return;
        }

        await RunRecoveryAsync("Recovery write", token =>
            PcmFlasher!.RecoveryWriteAsync(package, pcmType.Value, token));
    }

    // Null when the user cancels or picks a PCM that recovery cannot handle (rules in PcmLibrary).
    private async Task<PcmType?> PromptForRecoveryPcmTypeAsync()
    {
        Window? owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner == null)
            return null;

        var dialog = new PcmTypeSelectDialogBox(
            "The PCM could not be identified automatically." + Environment.NewLine +
            "Select the PCM type to continue:");

        if (await dialog.ShowDialog<bool?>(owner) != true)
            return null;

        if (!RecoveryMode.CanAttempt(dialog.SelectedPCMType, out string reason))
        {
            _logger.AddUserMessage(reason);
            await MessageBox.ShowAsync(reason, "PCM Recovery");
            return null;
        }

        return dialog.SelectedPCMType;
    }

    private async Task RunRecoveryAsync(string name, Func<CancellationToken, Task<bool>> operation)
    {
        string outcome = "Error occurred.";
        try
        {
            IsOperationRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();

            await WaitForPcmReadyAsync();
            // Cancel pressed during that wait must stop here, before anything is sent.
            _cancellationTokenSource.Token.ThrowIfCancellationRequested();

            StatusText = name + "...";
            // On a worker thread, as for a normal read or write: the device calls block.
            CancellationToken token = _cancellationTokenSource.Token;
            bool success = await Task.Run(() => operation(token));
            outcome = name + (success ? " completed." : " failed.");
            if (success) RememberConnectionVerified();
        }
        catch (OperationCanceledException)
        {
            _logger.AddUserMessage(name + " canceled by user.");
            outcome = "Canceled";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"{name} failed: {ex.Message}");
        }
        finally
        {
            StatusText = outcome;
            _lastKernelOperationUtc = DateTime.UtcNow;
            IsOperationRunning = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;

            await Task.Delay(2000);
            if (StatusText == outcome)
                StatusText = "Ready";
        }
    }
}
