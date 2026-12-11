using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PCMHammerAvalonia.Views.DialogBoxes;

public partial class ChangeVinView : UserControl
{
    public ChangeVinView()
    {
        InitializeComponent();
    }

#if ANDROID
    // The phone has no keyboard shortcuts to reach the box, so open with the caret ready to
    // type. Desktop keeps the dialog's behaviour: it does not take focus on open.
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        VinTextBox.Focus();
    }
#endif
}
