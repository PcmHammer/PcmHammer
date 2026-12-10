using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Helpers;
using System.Collections.ObjectModel;

namespace PCMHammerAvalonia.ViewModels
{
    public partial class WriteTypeViewModel : ObservableObject
    {
        public ObservableCollection<WriteType> WriteTypes { get; }
        public ObservableCollection<PcmType> PCMTypes { get; }
        public string DetectionMessage { get; }
        public bool CanWrite { get; }

        #region Properties
        [ObservableProperty]
        public partial WriteType SelectedWriteType { get; set; }

        [ObservableProperty]
        public partial PcmType SelectedPCMType { get; set; }

        // TODO: This property will be used to silence the brick warning when using the "reset pin" to bypass the standard initialization sequence
        [ObservableProperty]
        public partial bool SuppressOSIDWarning { get; set; }
        #endregion

        // Events
        public event Action? RequestClose;
        public event Action? RequestAcceptandClose;

        // Commands
        [RelayCommand]
        public void CloseCommand() => RequestClose?.Invoke();
        [RelayCommand]
        public void AcceptAndCloseCommand() => RequestAcceptandClose?.Invoke();

        // Constructor
        public WriteTypeViewModel(OSIDInfo? detected = null, WriteType requested = WriteType.Calibration)
        {
            // What to offer and preselect comes from the shared rules the WinForms dialog uses.
            OperationOptions options = OperationOptions.For(detected);
            WriteTypes = [.. options.WriteTypes];
            DetectionMessage = options.DetectionMessage;
            CanWrite = options.CanWrite;
            SelectedWriteType = options.PreferredWriteType(requested);

            // Undefined is shown as "Auto (Query OSID)".
            PCMTypes = [PcmType.Undefined, .. OperationOptions.SelectablePcmTypes()];
            SelectedPCMType = detected is { IsSupported: true } && PCMTypes.Contains(detected.HardwareType)
                ? detected.HardwareType
                : PcmType.Undefined;
        }
    }
}
