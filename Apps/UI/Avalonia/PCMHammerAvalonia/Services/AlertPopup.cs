using Avalonia.Threading;
using PCMHammerAvalonia.Views;
#if ANDROID
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
#endif

namespace PCMHammerAvalonia.Services
{
    // The pop-ups behind PcmLibrary's alerts and questions. The library passes the message first, then the title.
    public static class AlertPopup
    {
        // A Yes/No question. Yes is true; No, and closing the box, are false.
        public static async Task<bool> AskYesNoAsync(string message, string title)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
#if ANDROID
                // Android has no windows to own a message box, so use an in-page dialog.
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
#else
                return await MessageBox.ShowAsync(message, title, MessageBoxButton.YesNo) == MessageBoxResult.Yes;
#endif
            });
        }

        public static async Task ShowAsync(string message, string title)
        {
            // A read or write can raise an alert from a worker thread.
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
#if ANDROID
                // Android has no windows to own a message box, so use an in-page dialog.
                var dialog = new FAContentDialog
                {
                    Title = title,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                };

                TopLevel? topLevel = MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
                if (topLevel != null) await dialog.ShowAsync(topLevel);
                else await dialog.ShowAsync();
#else
                await MessageBox.ShowAsync(message, title);
#endif
            });
        }
    }
}
