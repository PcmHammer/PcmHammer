using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PCMHammerAvalonia.ViewModels;

public partial class UserDefinedKeyViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    private string _userDefinedKey = string.Empty;

    /// <summary>The key that was entered, once OK has accepted it.</summary>
    public UInt16 Key { get; private set; }

    public event Action<bool>? RequestClose;

    public UserDefinedKeyViewModel() { }

    public UserDefinedKeyViewModel(string initialKey)
    {
        UserDefinedKey = initialKey;
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);

    // As in WinForms: OK needs some text, and does nothing unless that text is a hex number.
    private bool CanAccept() => !string.IsNullOrEmpty(UserDefinedKey);

    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void Accept()
    {
        if (UInt16.TryParse(UserDefinedKey, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out UInt16 key))
        {
            Key = key;
            RequestClose?.Invoke(true);
        }
    }
}