using System;
using System.Threading.Tasks;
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

    // Like the WinForms logger: closing with an unsaved profile asks Save / Don't save / Cancel. A recording
    // that has not been saved gets the same question, since it only exists in a temporary folder until then.
    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (!vm.IsProfileModified && !vm.HasUnsavedRecording && !vm.IsRecording)
        {
            return;
        }

        // The window stays open while the questions are asked; it is closed again once there are answers.
        e.Cancel = true;

        // X pressed again while a question is already on screen: it is being asked, so do nothing.
        if (_closePromptOpen)
        {
            return;
        }

        _closePromptOpen = true;
        try
        {
            if (vm.IsProfileModified && !await this.ConfirmProfileAsync(vm))
            {
                return;
            }

            // A recording still being written is closed first, so it can be offered for saving like any other.
            await vm.StopRecordingAsync();
            if (!await vm.ResolveUnsavedRecordingAsync())
            {
                return;
            }

            _closeConfirmed = true;
            this.Close();
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    /// <summary>Save / Don't save / Cancel for the profile. True means the window may close.</summary>
    private async Task<bool> ConfirmProfileAsync(MainWindowViewModel vm)
    {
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
        if (answer == FAContentDialogResult.None)
        {
            return false;
        }

        if (answer == FAContentDialogResult.Primary)
        {
            await vm.SaveProfileCommand.ExecuteAsync(null);

            // Still modified: the save was cancelled or failed, so stay open rather than lose the changes.
            return !vm.IsProfileModified;
        }

        return true;
    }
}
