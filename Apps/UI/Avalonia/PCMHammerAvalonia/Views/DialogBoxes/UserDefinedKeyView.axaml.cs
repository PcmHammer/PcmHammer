using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PCMHammerAvalonia.Views.DialogBoxes;

public partial class UserDefinedKeyView : UserControl
{
    public UserDefinedKeyView()
    {
        InitializeComponent();

        // Only hex digits can be typed, as in WinForms.
        UserDefinedKeyTextBox.AddHandler(TextInputEvent, OnKeyTextInput, RoutingStrategies.Tunnel);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        UserDefinedKeyTextBox.Focus();
    }

    private void OnKeyTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text?.All(Uri.IsHexDigit) == false)
        {
            e.Handled = true;
        }
    }
}
