using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using CommunityToolkit.Mvvm.Input;
using PcmSuite.Base.UI.Services;
using PcmSuite.Base.UI.Views;
using PCMLoggerAvalonia.ViewModels;
using Button = Avalonia.Controls.Button;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Path = System.IO.Path;
using TextWrapping = Avalonia.Media.TextWrapping;
using Thickness = Avalonia.Thickness;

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
        this.Opened += this.OnWindowOpened;
        Menu.AboutCommand = new RelayCommand(ShowAbout);
        // Choosing anything else (a button, or a menu command) closes the Help and Credits tabs, so the result of
        // what was chosen is not hidden behind them.
        AddHandler(Button.ClickEvent, AnyButtonClicked, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(MenuItem.ClickEvent, AnyMenuItemClicked, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Menu.CreditsCommand = new RelayCommand(() => ShowPage("Credits"));
        CreditsCatalog.Add(new CreditsPart("PCM Hammer", ReadCredits));

        // The frame's Connect button and Settings page replace the Logger's own: hide those.
        if (DataContext is MainWindowViewModel vm)
        {
            ApplyFrame(vm);
        }

        this.DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel changed)
            {
                ApplyFrame(changed);
            }
        };
    }

    private void ApplyFrame(MainWindowViewModel vm)
    {
        vm.ShowConnectButton = false;
        vm.ShowSettingsTab = false;
        vm.InFrame = true;
        vm.ShowHelpTab = false;
        // The first tab is the hidden Configuration page, so start on Parameters once the window is on screen.
        Dispatcher.UIThread.Post(() => ShowPage("Parameters"), DispatcherPriority.Loaded);
    }

    private static string ReadCredits()
    {
        using System.IO.Stream stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://PCMLoggerAvalonia/credits.html"));
        using System.IO.StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private void Settings_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ShowPage("Settings");

    private void Page_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string page })
        {
            ShowPage(page);
        }
    }

    // Shows a Logger page by its tab header. Settings is the Configuration tab shown on its own, without the toolbar
    // or the tab row; leaving it for another page brings both back.
    private void ShowPage(string page)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        vm.IsSettingsPage = page == "Settings";
        if (page == "Dashboard")
        {
            vm.ShowDashboard = true;
        }
        else if (page == "Monitors")
        {
            vm.ShowMonitors = true;
        }
        else if (page == "Help")
        {
            vm.ShowHelpTab = true;
        }
        else if (page == "Credits")
        {
            vm.ShowCreditsTab = true;
        }

        string header = page == "Settings" ? "Configuration" : page;
        Dispatcher.UIThread.Post(
            () =>
            {
                TabControl? tabs = this.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
                TabItem? item = tabs?.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == header);
                if (tabs != null && item != null)
                {
                    // The Credits page is drawn the first time it is asked for.
                    if (page == "Credits" && item.Content == null)
                    {
                        var view = new MarkdownView();
                        view.Render(CreditsCatalog.BuildMarkdown());
                        item.Content = view;
                    }

                    tabs.SelectedItem = item;
                }
            },
            DispatcherPriority.Loaded);
    }

    private void CloseDocuments()
    {
        if (DataContext is not MainWindowViewModel vm || (!vm.ShowHelpTab && !vm.ShowCreditsTab))
        {
            return;
        }

        vm.ShowHelpTab = false;
        vm.ShowCreditsTab = false;
        TabControl? tabs = this.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
        if (tabs?.SelectedItem is TabItem { Header: "Help" or "Credits" })
        {
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == "Parameters");
        }
    }

    // The tabs' own close buttons (they carry a Tag) and the links inside the pages (buttons too) leave the pages open.
    private void AnyButtonClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        // (A page's content is hosted by the tab control, not inside its tab item, so look for the page itself.)
        if (e.Source is Button { Tag: string }
            || (e.Source as Avalonia.Visual)?.GetVisualAncestors().Any(v => v is Controls.HelpView || v is MarkdownView || v is Controls.MarkdownView) == true)
        {
            return;
        }

        CloseDocuments();
    }

    // Only commands close the pages: not a menu that merely opens a submenu, and not the items that open a page.
    private void AnyMenuItemClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (e.Source is not MenuItem { HasSubMenu: false } item)
        {
            return;
        }

        string header = (item.Header as string ?? string.Empty).Replace("_", string.Empty);
        if (header is "Documentation" or "Credits" or "About")
        {
            return;
        }

        CloseDocuments();
    }

    // Logger > Read Trouble Codes: shows the Trouble Codes page, where the result appears, then reads.
    private void ReadTroubleCodes_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            ShowPage("Trouble Codes");
            vm.ReadCodesCommand.Execute(null);
        }
    }

    // Logger > Load Log for Playback: shows the Monitors page, where a saved log plays back, then asks for the log.
    private void LoadLogForPlayback_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            ShowPage("Monitors");
            vm.LoadLogCommand.Execute(null);
        }
    }

    private void Exit_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

    private async void DeviceConnection_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            await vm.SelectDeviceAsync(this);
        }
    }

    private void ShowAbout()
    {
        // As in WinForms and PcmHammer: "Build: <date>" for a development build, "Version: x.y.z" for a release.
        string version = PcmHacking.AppInfo.GetVersionOrBuildLine(Generated.BuildTime);
        new InfoWindow("About " + AppIdentity.Name, AppIdentity.Name + "\n" + AppIdentity.Subtitle + "\n" + version).ShowDialog(this);
    }

    // A recording is kept in a temporary folder until it is saved, so if the logger crashed (or was killed) while
    // recording, the data is still there. Offer it back at start-up; nothing is deleted without being asked.
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        // Alt-key shortcuts are ignored while no control in the window has the keyboard focus, which is how a
        // window starts, so give the first tab header the focus once the window is laid out.
        Dispatcher.UIThread.Post(
            () => this.GetVisualDescendants().OfType<TabItem>().FirstOrDefault()?.Focus(),
            DispatcherPriority.Loaded);

        if (this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        List<MainWindowViewModel.LeftoverRecording> left = vm.FindLeftoverRecordings();
        while (left.Count > 0)
        {
            FAContentDialogResult answer = await this.AskAboutLeftoverRecordingsAsync(vm, left);
            if (answer == FAContentDialogResult.Primary)
            {
                // One Save As per recording; one that is cancelled or fails stays in the list and is offered again.
                foreach (MainWindowViewModel.LeftoverRecording recording in left.ToArray())
                {
                    if (await vm.SaveLeftoverRecordingAsync(recording))
                    {
                        left.Remove(recording);
                    }
                }
            }
            else if (answer == FAContentDialogResult.Secondary)
            {
                if (await this.ConfirmDeleteLeftoverRecordingsAsync(left.Count))
                {
                    vm.DeleteLeftoverRecordings(left);
                    left.Clear();
                }
            }
            else
            {
                return;   // Not now: they stay where they are, and are offered again next time.
            }
        }
    }

    private async Task<FAContentDialogResult> AskAboutLeftoverRecordingsAsync(
        MainWindowViewModel vm, List<MainWindowViewModel.LeftoverRecording> left)
    {
        StackPanel content = new() { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = (left.Count == 1 ? "A recording was" : left.Count + " recordings were")
                + " left behind the last time the logger closed unexpectedly (for example after a crash). "
                + "Nothing is deleted unless you choose Delete.",
            TextWrapping = TextWrapping.Wrap,
        });

        foreach (MainWindowViewModel.LeftoverRecording recording in left)
        {
            content.Children.Add(new TextBlock
            {
                Text = $"{Path.GetFileName(recording.Path)}: {recording.Frames:N0} frames, "
                    + $"{Math.Max(1, recording.Bytes / 1024):N0} KB, {recording.Modified:MMM d, h:mm tt}",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 0, 0, 0),
            });
        }

        Button open = new() { Content = "Open the folder", HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += async (_, _) => await vm.OpenLeftoverRecordingsFolderAsync();
        content.Children.Add(open);

        FAContentDialog dialog = new()
        {
            Title = left.Count == 1 ? "Recording left behind" : "Recordings left behind",
            Content = new ScrollViewer { Content = content, MaxHeight = 360 },
            PrimaryButtonText = "Save…",
            SecondaryButtonText = "Delete",
            CloseButtonText = "Not now",
            DefaultButton = FAContentDialogButton.Primary,
        };

        return await dialog.ShowAsync(this);
    }

    private async Task<bool> ConfirmDeleteLeftoverRecordingsAsync(int count)
    {
        FAContentDialog dialog = new()
        {
            Title = "Delete recordings",
            Content = new TextBlock
            {
                Text = (count == 1 ? "Delete this recording?" : $"Delete these {count} recordings?")
                    + " This cannot be undone.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close,
        };

        return await dialog.ShowAsync(this) == FAContentDialogResult.Primary;
    }

    // Like the WinForms logger: closing with an unsaved profile asks Save / Don't save / Cancel. A dashboard with
    // unsaved changes (an import, or an edited one) gets the same question, as in TunerPro, and so does a recording
    // that has not been saved, since it only exists in a temporary folder until then.
    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        vm.RefreshDashboardModified();
        if (!vm.IsProfileModified && !vm.IsDashboardModified && !vm.HasUnsavedRecording && !vm.IsRecording)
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

            if (vm.IsDashboardModified && !await this.ConfirmDashboardAsync(vm))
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
    private Task<bool> ConfirmProfileAsync(MainWindowViewModel vm) =>
        this.ConfirmSaveAsync(
            $"'{vm.ProfileName}' has unsaved changes. Save them before closing?",
            () => vm.SaveProfileCommand.ExecuteAsync(null),
            () => vm.IsProfileModified);

    /// <summary>Save / Don't save / Cancel for the dashboard. True means the window may close.</summary>
    private Task<bool> ConfirmDashboardAsync(MainWindowViewModel vm) =>
        this.ConfirmSaveAsync(
            $"The dashboard '{vm.ActiveDashboardName}' has unsaved changes. Save it before closing?",
            () => vm.SaveDashboardCommand.ExecuteAsync(null),
            () => vm.IsDashboardModified);

    /// <summary>Ask Save / Don't save / Cancel about one thing. True means the window may close: it was saved, or the
    /// user chose not to. Saving can be cancelled (a name is asked for, or the save fails); the thing is then still
    /// unsaved, and the window stays open rather than lose it.</summary>
    private async Task<bool> ConfirmSaveAsync(string message, Func<Task> save, Func<bool> stillUnsaved)
    {
        FAContentDialog dialog = new()
        {
            Title = "Unsaved changes",
            Content = new TextBlock
            {
                Text = message,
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
            await save();
            return !stillUnsaved();
        }

        return true;
    }
}
