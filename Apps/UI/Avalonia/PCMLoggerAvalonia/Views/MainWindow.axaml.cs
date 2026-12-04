using System;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using PCMLoggerAvalonia.ViewModels;

namespace PCMLoggerAvalonia.Views;

// Thin desktop host for MainView. The UI and its behaviour live in MainView (a UserControl) so the
// same content can run as a mobile single-view root; this window just hosts it on desktop.
public partial class MainWindow : Window
{
    private bool _closeConfirmed;
    private bool _closePromptOpen;

    public MainWindow()
    {
        InitializeComponent();
        this.Closing += this.OnWindowClosing;
    }

    // Like the WinForms logger: closing with an unsaved profile asks Save / Don't save / Cancel.
    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || this.DataContext is not MainWindowViewModel vm || !vm.IsProfileModified)
        {
            return;
        }

        // The window stays open while the question is asked; it is closed again once there is an answer.
        e.Cancel = true;

        // X pressed again while the question is already on screen: it is being asked, so do nothing.
        if (_closePromptOpen)
        {
            return;
        }

        _closePromptOpen = true;

        FAContentDialog dialog = new()
        {
            Title = "Unsaved changes",
            Content = new TextBlock
            {
                Text = $"'{vm.ProfileName}' has unsaved changes. Save them before closing?",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            },
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Don't save",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Primary,
        };

        FAContentDialogResult answer = await dialog.ShowAsync(this);
        _closePromptOpen = false;
        if (answer == FAContentDialogResult.None)
        {
            return;
        }

        if (answer == FAContentDialogResult.Primary)
        {
            await vm.SaveProfileCommand.ExecuteAsync(null);

            // Still modified: the save was cancelled or failed, so stay open rather than lose the changes.
            if (vm.IsProfileModified)
            {
                return;
            }
        }

        _closeConfirmed = true;
        this.Close();
    }
}
