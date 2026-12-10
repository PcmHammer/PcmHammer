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
        public PcmSelectViewModel(string? prompt)
        {
            Prompt = prompt;
            PCMTypes = prompt == null
                ? [.. Enum.GetValues<PcmType>()]
                : [.. OperationOptions.SelectablePcmTypes()];
        }
    }
}
