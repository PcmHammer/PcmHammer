using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PcmHacking;
using PcmHacking.UI;
using PCMHammerAvalonia.Helpers;
using PCMHammerAvalonia.ViewModels;
using CommunityToolkit.Mvvm.Input;
using PcmSuite.Base.UI.Services;
using PcmSuite.Base.UI.Views;
using System;

namespace PCMHammerAvalonia.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private bool _isCleanedUp = false;
    private bool _isBusyMessageOpen = false;

    // Where the window is when it is in its normal state, kept so that closing it maximized (or minimized)
    // still saves the place it will come back to.
    private PixelPoint _normalPosition;
    private Size _normalSize;
    private DispatcherTimer _placementSettled = null!;

    private void RecordNormalPlacement()
    {
        if (WindowState == WindowState.Normal)
        {
            _normalPosition = Position;
            _normalSize = new Size(Width, Height);
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        Menu.CreditsCommand = new RelayCommand(() => ShowDocument(CreditsTab, CreditsViewContainer, HelpPages.CreditsMarkdown));
        Menu.AboutCommand = new RelayCommand(ShowAbout);
        // Choosing anything else (a button, or a menu command) closes the Help and Credits tabs, so the result of
        // what was chosen is not hidden behind them.
        AddHandler(Avalonia.Controls.Button.ClickEvent, AnyButtonClicked, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(MenuItem.ClickEvent, AnyMenuItemClicked, RoutingStrategies.Bubble, handledEventsToo: true);
        // As WinForms: the title carries the build date (or release version), e.g. "PCM Hammer Build: 2026-12-12 07:45:35".
        Title = AppInfo.GetNameAndVersion("PCM Hammer", Generated.BuildTime).Replace('\n', ' ');
        _viewModel = new MainWindowViewModel(this);
        DataContext = _viewModel;

        RestoreWindowPlacement();

        // Moves and resizes arrive before the window state changes, so a window being maximized would look like
        // a normal window that grew. Only record a place once it has stayed put for a moment and the window is
        // still normal: a maximize passes through in milliseconds and is never recorded.
        _placementSettled = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _placementSettled.Tick += (_, _) =>
        {
            _placementSettled.Stop();
            RecordNormalPlacement();
        };
        PositionChanged += (_, _) => { _placementSettled.Stop(); _placementSettled.Start(); };
        Resized += (_, _) => { _placementSettled.Stop(); _placementSettled.Start(); };

        // Both log tabs follow the newest lines while they are at the bottom, as the WinForms log does.
        ResultsScrollViewer.ScrollChanged += OnLogScrollChanged;
        DebugScrollViewer.ScrollChanged += OnLogScrollChanged;

        // Ctrl+F opens the find bar and Esc closes it, wherever the focus is (tunnelled, so a control that has
        // the focus cannot swallow the key first).
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        SearchBox.KeyDown += OnSearchBoxKeyDown;
        SearchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                RunSearch();
            }
        };
        MainTabControl.SelectionChanged += (_, e) =>
        {
            // The tab control's own selection events also arrive from the controls inside it.
            if (e.Source == MainTabControl && SearchBar.IsVisible)
            {
                RunSearch();
            }
        };
    }

    // The log on the active tab (Debug, else Results) is the one the find bar searches, as in WinForms.
    private SelectableTextBlock ActiveLogText => MainTabControl.SelectedItem == DebugTab ? DebugLogTextBox : ResultsLogTextBox;
    private ScrollViewer ActiveLogScroll => MainTabControl.SelectedItem == DebugTab ? DebugScrollViewer : ResultsScrollViewer;

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            ShowSearchBar();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && SearchBar.IsVisible)
        {
            HideSearchBar();
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            StepSearch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : +1);
            e.Handled = true;
        }
    }

    private void SearchNext_Click(object? sender, RoutedEventArgs e) => StepSearch(+1);
    private void SearchPrevious_Click(object? sender, RoutedEventArgs e) => StepSearch(-1);
    private void SearchClose_Click(object? sender, RoutedEventArgs e) => HideSearchBar();

    private void ShowSearchBar()
    {
        SearchBar.IsVisible = true;
        SearchBox.Focus();
        SearchBox.SelectAll();
        RunSearch();
    }

    private void HideSearchBar()
    {
        SearchBar.IsVisible = false;
        ResultsLogTextBox.ClearSelection();
        DebugLogTextBox.ClearSelection();
        ActiveLogText.Focus();
    }

    // Run the current query against the active log and jump to the first match.
    private void RunSearch()
    {
        ResultsLogTextBox.ClearSelection();
        DebugLogTextBox.ClearSelection();
        StepSearch(+1, fromStart: true);
    }

    // Select the next (+1) or previous (-1) match and bring it into view. Wraps around. The log keeps growing while
    // the bar is open, so the matches are found again each time instead of being remembered by position.
    private void StepSearch(int direction, bool fromStart = false)
    {
        SelectableTextBlock log = ActiveLogText;
        string? query = SearchBox.Text;
        var matches = LogSearch.FindLines(PcmHacking.UI.LogLinks.GetShownText(log), query);
        if (matches.Count == 0)
        {
            log.ClearSelection();
            SearchStatus.Text = string.IsNullOrEmpty(query) ? string.Empty : "0/0";
            return;
        }

        int current = fromStart ? -1 : Math.Min(log.SelectionStart, log.SelectionEnd);
        int index;
        if (direction >= 0)
        {
            index = matches.FindIndex(m => m.Start > current);
            if (index < 0) index = 0;
        }
        else
        {
            index = matches.FindLastIndex(m => m.Start < current);
            if (index < 0) index = matches.Count - 1;
        }

        Helpers.LogSearch.Match match = matches[index];
        log.SelectionStart = match.Start;
        log.SelectionEnd = match.Start + match.Length;
        SearchStatus.Text = $"{index + 1}/{matches.Count}";
        ScrollToCharacter(log, ActiveLogScroll, match.Start);
    }

    // Put the line holding this character in the middle of the visible part of the log.
    private static void ScrollToCharacter(SelectableTextBlock log, ScrollViewer scroll, int index)
    {
        Rect rect = log.TextLayout.HitTestTextPosition(index);
        double y = Math.Max(0, rect.Y - scroll.Viewport.Height / 2);
        scroll.Offset = new Vector(0, y);
    }

    // When a log grows and was parked at (or within a few lines of) the bottom, stay at the bottom. If the
    // user has scrolled up to read, leave their position alone.
    private static void OnLogScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroll || e.ExtentDelta.Y <= 0)
        {
            return;
        }

        double oldBottom = (scroll.Offset.Y - e.OffsetDelta.Y) + (scroll.Viewport.Height - e.ViewportDelta.Y);
        double oldExtent = scroll.Extent.Height - e.ExtentDelta.Y;
        if (oldBottom >= oldExtent - 40)
        {
            scroll.ScrollToEnd();
        }
    }

    private async void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        // If cleanup has finished, allow the window to close normally
        if (_isCleanedUp) return;

        // Closing in the middle of an operation can leave the PCM unusable, so refuse, as WinForms does.
        if (_viewModel is not null && _viewModel.IsOperationRunning)
        {
            e.Cancel = true;

            // The taskbar's Close can ask again while the message is up; show only one.
            if (_isBusyMessageOpen) return;
            _isBusyMessageOpen = true;
            await MessageBox.ShowAsync(
                "There is an operation in progress. End this before exiting the app.",
                "PCM Hammer",
                MessageBoxButton.OK,
                this);
            _isBusyMessageOpen = false;
            return;
        }

        // Remember where the window is, if the user asked for that. Done here, once the close is certain.
        SaveWindowPlacement();

        // Stop the window from closing immediately
        e.Cancel = true;

        if (_viewModel is not null)
        {
            _viewModel.StatusText = "Saving logs and cleaning up hardware connections...";

            // Await the shutdown process completely off the main UI thread
            await _viewModel.HandleApplicationShutdownAsync();
        }

        // Set flag and re-trigger close cleanly on the UI Thread
        _isCleanedUp = true;
        Dispatcher.UIThread.Post(Close);
    }

    // "Main Window Persistence": put the window back where it was, at the size it was, if the user turned it on.
    // A minimized window comes back normal (as in WinForms), and a position that is on no screen any more
    // (a monitor was unplugged) is ignored, so the window cannot open out of reach.
    private void RestoreWindowPlacement()
    {
        _normalPosition = Position;
        _normalSize = new Size(Width, Height);

        Models.AppSettings saved = _viewModel.PersistedSettings;
        if (!saved.MainWindowPersistence || saved.MainWindowWidth <= 0 || saved.MainWindowHeight <= 0)
        {
            return;
        }

        Width = Math.Max(saved.MainWindowWidth, 400);
        Height = Math.Max(saved.MainWindowHeight, 300);
        _normalSize = new Size(Width, Height);

        PixelPoint point = new PixelPoint(saved.MainWindowX, saved.MainWindowY);
        if (IsTitleBarOnAScreen(point))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = point;
            _normalPosition = point;
        }

        if (saved.MainWindowState == nameof(WindowState.Maximized))
        {
            WindowState = WindowState.Maximized;
        }
    }

    // True if the top-left part of a window at this point lies on some screen, where it can be grabbed.
    private bool IsTitleBarOnAScreen(PixelPoint point)
    {
        if (Screens?.All is not { Count: > 0 } screens)
        {
            return true;
        }

        PixelRect grip = new PixelRect(point.X, point.Y, 100, 40);
        foreach (Screen screen in screens)
        {
            PixelRect visible = screen.WorkingArea.Intersect(grip);
            if (visible.Width >= 50 && visible.Height >= 20)
            {
                return true;
            }
        }

        return false;
    }

    private void SaveWindowPlacement()
    {
        Models.AppSettings settings = _viewModel.PersistedSettings;
        if (!settings.MainWindowPersistence)
        {
            return;
        }

        RecordNormalPlacement();

        // A maximized window is saved as maximized, with the bounds it will go back to; anything else
        // (minimized, full screen) comes back as a normal window.
        settings.MainWindowState = WindowState == WindowState.Maximized ? nameof(WindowState.Maximized) : nameof(WindowState.Normal);
        settings.MainWindowX = _normalPosition.X;
        settings.MainWindowY = _normalPosition.Y;
        settings.MainWindowWidth = _normalSize.Width;
        settings.MainWindowHeight = _normalSize.Height;
        _viewModel.SavePersistedSettings();
    }

    // Help and Credits show in the Results / Debug Log area, as tabs that appear when chosen from the menu bar
    // and go away with their close button. Each page is drawn the first time it is shown.
    private void ShowDocument(TabItem tab, Border container, Func<string> markdown)
    {
        if (container.Child == null)
        {
            MarkdownView view = new();
            view.Render(markdown());
            container.Child = view;
        }

        tab.IsVisible = true;
        MainTabControl.SelectedItem = tab;
    }

    private void CloseDocument_Click(object? sender, RoutedEventArgs e)
    {
        TabItem? tab = (sender as Avalonia.Controls.Button)?.Tag as string == nameof(HelpTab) ? HelpTab : CreditsTab;
        tab.IsVisible = false;
        if (ReferenceEquals(MainTabControl.SelectedItem, tab))
        {
            MainTabControl.SelectedIndex = 0;
        }

        e.Handled = true;
    }

    private void CloseDocuments()
    {
        foreach (TabItem tab in new[] { HelpTab, CreditsTab })
        {
            if (tab.IsVisible)
            {
                tab.IsVisible = false;
                if (ReferenceEquals(MainTabControl.SelectedItem, tab))
                {
                    MainTabControl.SelectedIndex = 0;
                }
            }
        }
    }

    // The tabs' own close buttons are handled by CloseDocument_Click (they carry a Tag).
    private void AnyButtonClicked(object? sender, RoutedEventArgs e)
    {
        // The close buttons, and the links inside the pages themselves (they are buttons too), leave the pages open.
        if (e.Source is Avalonia.Controls.Button { Tag: string }
            || (e.Source as Visual)?.FindAncestorOfType<MarkdownView>() != null)
        {
            return;
        }

        CloseDocuments();
    }

    // Only commands close the pages: not a menu that merely opens a submenu, and not the items that open a page.
    private void AnyMenuItemClicked(object? sender, RoutedEventArgs e)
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

    private void Documentation_Click(object? sender, RoutedEventArgs e) => ShowDocument(HelpTab, HelpViewContainer, HelpPages.HelpMarkdown);

    private void ShowAbout()
    {
        // "Build: <date>" for a development build, "Version x.y.z" once a release stamps the version, the same line
        // the title bar and the log use.
        string version = AppInfo.GetVersionOrBuildLine(Generated.BuildTime);
        new InfoWindow("About " + AppIdentity.Name, AppIdentity.Name + "\n" + AppIdentity.Subtitle + "\n" + version).ShowDialog(this);
    }
}