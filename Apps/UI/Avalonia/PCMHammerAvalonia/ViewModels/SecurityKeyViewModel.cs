using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;

namespace PCMHammerAvalonia.ViewModels;

/// <summary>
/// The prompt for a PCM's external security key (the E92 and similar): it shows the seed the PCM returned, so the
/// key can be worked out elsewhere, and takes the key back. As in WinForms, OK needs exactly as many hex bytes as the seed has.
/// </summary>
public partial class SecurityKeyViewModel : ObservableObject
{
    private readonly int _byteCount;

    public SecurityKeyViewModel() : this(PcmType.Undefined, new byte[5]) { }

    public SecurityKeyViewModel(PcmType pcmType, byte[] seed)
    {
        _byteCount = seed.Length;
        Title = pcmType + " Security Key";
        PromptText = "The " + pcmType + " returned this security seed:";
        SeedText = seed.ToHex(string.Empty);
        EnterText = "Enter the " + _byteCount + "-byte key (hex):";

        // Room for a space between the bytes.
        MaxKeyLength = _byteCount * 3;
    }

    public string Title { get; }

    public string PromptText { get; }

    public string SeedText { get; }

    public string EnterText { get; }

    public int MaxKeyLength { get; }

    [ObservableProperty]
    private string _keyText = string.Empty;

    [ObservableProperty]
    private string _errorText = string.Empty;

    /// <summary>The key that was entered, once OK has accepted it.</summary>
    public byte[]? KeyBytes { get; private set; }

    public event Action<bool>? RequestClose;

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);

    [RelayCommand]
    private void Accept()
    {
        byte[]? key = Utility.TryParseHex(KeyText);
        if (key == null || key.Length != _byteCount)
        {
            ErrorText = "Enter exactly " + _byteCount + " hex bytes (" + (_byteCount * 2) + " hex digits).";
            return;
        }

        KeyBytes = key;
        RequestClose?.Invoke(true);
    }
}
