using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PcmSuite.Base.UI.Services;

/// <summary>Makes Esc close a dialog: any window that has an owner closes when Esc reaches it unhandled. Main windows have no owner and are left alone.</summary>
public static class DialogEscape
{
    static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        InputElement.KeyDownEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && window.Owner != null)
            {
                e.Handled = true;
                window.Close();
            }
        }, RoutingStrategies.Bubble);
    }
}
