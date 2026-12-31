using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PCMHammerAvalonia.Views.DialogBoxes;

public partial class SecurityKeyView : UserControl
{
    public SecurityKeyView()
    {
        InitializeComponent();

        // Only hex digits and the spaces between bytes can be typed.
        SecurityKeyTextBox.AddHandler(TextInputEvent, OnKeyTextInput, RoutingStrategies.Tunnel);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        SecurityKeyTextBox.Focus();
    }

    private void OnKeyTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text?.All(c => Uri.IsHexDigit(c) || c == ' ') == false)
        {
            e.Handled = true;
        }
    }
}
