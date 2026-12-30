using Avalonia.Controls;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// A question with two answers, for things that should not happen by a stray click (taking the adapter from the Logger, starting a read or a write).
/// Cancel is the default button, so Enter and Escape both decline.
/// </summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    /// <summary>Shows the question over <paramref name="owner"/>. True only when the person pressed the confirm button. <paramref name="danger"/> gives it the red look.</summary>
    public static async Task<bool> AskAsync(Window owner, string title, string message, string confirmText, bool danger = false)
    {
        ConfirmDialog dialog = new() { Title = title };
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = confirmText;
        if (danger) dialog.ConfirmButton.Classes.Add("danger");
        dialog.CancelButton.Click += (_, _) => dialog.Close(false);
        dialog.ConfirmButton.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(owner);
    }
}
