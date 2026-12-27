using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using PCMLoggerAvalonia.Views;

namespace PCMLoggerAvalonia.Services
{
    // Pop-ups for places outside the MainView's own dialog methods (e.g. MainActivity, which has no
    // View instance of its own to host a dialog). Reuses the same FAContentDialog-via-MainView.Current
    // approach the rest of the Logger's UI already relies on for overlay dialogs.
    public static class AlertPopup
    {
        // A Yes/No question. Yes is true; No, and closing the box, are false.
        public static async Task<bool> AskYesNoAsync(string message, string title)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new FAContentDialog
                {
                    Title = title,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = "Yes",
                    CloseButtonText = "No",
                    DefaultButton = FAContentDialogButton.Close,
                };

                TopLevel? topLevel = MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
                FAContentDialogResult result = topLevel != null ? await dialog.ShowAsync(topLevel) : await dialog.ShowAsync();
                return result == FAContentDialogResult.Primary;
            });
        }
    }
}
