using System.Threading.Tasks;
using Avalonia.Controls;
using PcmHacking;
using PcmHacking.UI;

namespace PCMLoggerAvalonia.ViewModels;

// Select Device: the picker PcmHammer uses (Apps/UI/Avalonia/Shared/DevicePicker), fed from and saved to the
// logger's own settings. A window on the desktop, an in-page dialog on a phone.
public partial class MainWindowViewModel
{
    /// <summary>Choose the PCM's interface.</summary>
    public async Task SelectDeviceAsync(TopLevel? topLevel)
    {
        // As in WinForms, release the interface first so that Auto Detect and Test can open it, and connect
        // again afterwards (to the new choice, or to the old one if the dialog is cancelled).
        bool wasConnected = this.IsConnected;
        if (wasConnected)
        {
            await this.Disconnect();
        }

        string category = this.NoInterface
            ? DeviceConstants.DeviceCategoryNone
            : this.UseJ2534
                ? DeviceConstants.DeviceCategoryJ2534
                : string.IsNullOrEmpty(this.SelectedPortName)
                    ? string.Empty
                    : DeviceConstants.DeviceCategorySerial;

        DevicePickerChoice? choice = await ShowPickerAsync(
            topLevel,
            new DevicePickerChoice(
                category,
                this.SelectedPortName ?? string.Empty,
                this.SelectedDeviceType ?? string.Empty,
                this.SelectedJ2534Device ?? string.Empty,
                this.Enable4x));

        if (choice == null)
        {
            if (wasConnected)
            {
                await this.Connect();
            }

            return;
        }

        this.NoInterface = choice.Category == DeviceConstants.DeviceCategoryNone;
        this.UseJ2534 = choice.Category == DeviceConstants.DeviceCategoryJ2534;
        this.SelectedPortName = NullIfEmpty(choice.SerialPort);

        // No type means the adapter is detected on Connect, which is what settings saved before this hold.
        this.SelectedDeviceType = NullIfEmpty(choice.SerialDeviceType);
        this.SelectedJ2534Device = NullIfEmpty(choice.J2534Device);
        this.Enable4x = choice.Enable4x;
        this.UpdateDeviceSummary();
        this.SaveDeviceSelection();

        if (wasConnected && !this.NoInterface)
        {
            await this.Connect();
        }
    }

    /// <summary>Choose the interface for the auxiliary bus with the same picker.</summary>
    public async Task SelectAuxiliaryDeviceAsync(TopLevel? topLevel)
    {
        DeviceSelection current = this.AuxiliarySelection;
        DevicePickerChoice? choice = await ShowPickerAsync(
            topLevel,
            new DevicePickerChoice(
                current.IsSelected ? current.Category : DeviceConstants.DeviceCategoryNone,
                current.SerialPort ?? string.Empty,
                current.SerialPortDeviceType ?? string.Empty,
                current.J2534DeviceType ?? string.Empty,
                false),
            "This interface watches a second bus; the PCM uses the one on the Configuration tab.",
            showPcmOptions: false);

        if (choice == null)
        {
            return;
        }

        await this.ChooseAuxiliaryDeviceAsync(
            choice.Category == DeviceConstants.DeviceCategoryNone
                ? DeviceSelection.None
                : new DeviceSelection(choice.Category, choice.J2534Device, choice.SerialPort, choice.SerialDeviceType));
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private async Task<DevicePickerChoice?> ShowPickerAsync(
        TopLevel? topLevel,
        DevicePickerChoice saved,
        string? note = null,
        bool showPcmOptions = true)
    {
        DevicePickerViewModel picker = new(_logger, saved) { Note = note, ShowPcmOptions = showPcmOptions };

#if ANDROID
        picker.ShowAlertAsync = (message, title) => DevicePickerOverlay.MessageAsync(topLevel, message, title);
        return await DevicePickerOverlay.ShowAsync(picker, topLevel) ? picker.Choice : null;
#else
        if (topLevel is not Window owner)
        {
            return null;
        }

        DevicePickerWindow window = new(picker);
        picker.ShowAlertAsync = (message, title) => DevicePickerOverlay.MessageAsync(window, message, title);
        return await window.ShowDialog<bool>(owner) ? picker.Choice : null;
#endif
    }
}
