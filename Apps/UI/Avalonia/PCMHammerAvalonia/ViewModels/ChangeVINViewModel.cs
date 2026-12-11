using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;

namespace PCMHammerAvalonia.ViewModels;

public partial class ChangeVinViewModel : ObservableObject
{
    public event Action<bool>? RequestClose;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OkCommand))]
    private string _vin = string.Empty;

    [ObservableProperty]
    private string _validationPrompt = "Enter a 17-character VIN.";

    // True when the VIN can be written, which is the 17-character rule only. A check digit that does not match
    // the standard is a warning, not a block, because CAN PCMs are routinely found with one (see VinAssessment).
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OkCommand))]
    private bool _isValid;

    // The latest assessment of the box. It holds the message, whether the VIN can be written, and the check digit
    // the Fix VIN button would apply.
    private VinAssessment _assessment = VinAssessment.Of(string.Empty);

    public ChangeVinViewModel(string initialVin)
    {
        Vin = initialVin?.ToUpperInvariant().Trim() ?? string.Empty;
        ValidateVin(Vin);
    }

    partial void OnVinChanged(string value)
    {
        // Sanitize to uppercase without triggering re-entrant setter loops
        string upperValue = value?.ToUpperInvariant() ?? string.Empty;
        if (Vin != upperValue)
        {
            Vin = upperValue;
            return;
        }

        ValidateVin(Vin);
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private void Ok()
    {
        if (IsValid)
        {
            RequestClose?.Invoke(true);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        RequestClose?.Invoke(false);
    }

    // Offered only when the check digit is what does not match, and only as a convenience: the VIN can be
    // written either way. Putting the fixed VIN in the box assesses it again, which disables this button.
    [RelayCommand(CanExecute = nameof(CanFixVin))]
    private void FixVin()
    {
        Vin = _assessment.ApplySuggestedCheckDigit(Vin);
    }

    private bool CanFixVin() => _assessment.SuggestedCheckDigit != 'X';

    private bool ValidateVin(string vin)
    {
        // The wording and the rules are the library's, so every front end says the same thing.
        _assessment = VinAssessment.Of(vin);
        ValidationPrompt = _assessment.Message;
        IsValid = _assessment.CanWrite;
        FixVinCommand.NotifyCanExecuteChanged();
        return IsValid;
    }
}