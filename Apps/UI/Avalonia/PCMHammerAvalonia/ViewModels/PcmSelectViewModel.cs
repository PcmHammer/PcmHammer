using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Helpers;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace PCMHammerAvalonia.ViewModels
{
    public partial class PcmSelectViewModel : ObservableObject
    {
        public ObservableCollection<PcmType> PCMTypes { get; }
        public string? Prompt { get; }
        public bool HasPrompt => Prompt != null;

        // Properties
        [ObservableProperty]
        public partial PcmType SelectedPCMType { get; set; }

        // Events
        public event Action? RequestClose;
        public event Action? RequestAcceptandClose;

        // Commands
        [RelayCommand]
        public void Close() => RequestClose?.Invoke();
        [RelayCommand]
        public void AcceptAndClose() => RequestAcceptandClose?.Invoke();

        // Constructor
        public PcmSelectViewModel() : this(null) { }

        // With a prompt the question is "which PCM is this?", so only real, supported types are listed.
        public PcmSelectViewModel(string? prompt) : this(prompt, includeAuto: false)
        {
        }

        // With includeAuto, "Auto (Query OSID)" comes first and is the default, followed by the supported types, as
        // the PCM Type box in WinForms' operation dialog does: Auto uses the OSID query, anything else forces that type.
        public PcmSelectViewModel(string? prompt, bool includeAuto)
        {
            Prompt = prompt;
            PCMTypes = includeAuto
                ? [PcmType.Undefined, .. OperationOptions.SelectablePcmTypes()]
                : prompt == null
                    ? [.. Enum.GetValues<PcmType>()]
                    : [.. OperationOptions.SelectablePcmTypes()];
        }
    }
}
