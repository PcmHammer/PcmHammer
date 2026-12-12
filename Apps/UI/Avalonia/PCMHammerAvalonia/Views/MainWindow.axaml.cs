using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PcmHacking.UI;
using PCMHammerAvalonia.ViewModels;
using System;

namespace PCMHammerAvalonia.Views;

public partial class MainWindow : ChromeWindow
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

        InitializeWebViews();

        // Both log tabs follow the newest lines while they are at the bottom, as the WinForms log does.
        ResultsScrollViewer.ScrollChanged += OnLogScrollChanged;
        DebugScrollViewer.ScrollChanged += OnLogScrollChanged;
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

    private void InitializeWebViews()
    {
        if (Design.IsDesignMode)
        {
            HelpViewContainer.Background = Avalonia.Media.Brushes.LightGray;
            HelpViewContainer.Child = new TextBlock
            {
                Text = "Help content would be displayed here.",
                Foreground = Avalonia.Media.Brushes.DarkGray,
                FontSize = 24,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            CreditsViewContainer.Background = Avalonia.Media.Brushes.LightGray;
            CreditsViewContainer.Child = new TextBlock
            {
                Text = "Credits content would be displayed here.",
                Foreground = Avalonia.Media.Brushes.DarkGray,
                FontSize = 24,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            return;
        }

#if ANDROID
        // Avalonia.Controls.WebView is desktop-only and is not referenced on Android; show the Help
        // and Credits content as plain text there instead of a native browser. (MainWindow itself is
        // not used on Android - the activity hosts MainView - but it must still compile for the head.)
        HelpViewContainer.Child = new TextBlock
        {
            Text = "Help is available in the desktop app.",
            Margin = new Thickness(16),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        CreditsViewContainer.Child = new TextBlock
        {
            Text = "Credits are available in the desktop app.",
            Margin = new Thickness(16),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
#else
        var helpWebView = new NativeWebView();
        var creditsWebView = new NativeWebView();

        LoadEmbeddedHtml("help.html", helpWebView);
        LoadEmbeddedHtml("credits.html", creditsWebView);

        HelpViewContainer.Child = helpWebView;
        CreditsViewContainer.Child = creditsWebView;
#endif
    }

#if !ANDROID
    private static void LoadEmbeddedHtml(string resourceName, NativeWebView browser)
    {
        try
        {
            Uri resourceUri = new($"avares://PCMHammerAvalonia/{resourceName}", UriKind.Absolute);

            if (AssetLoader.Exists(resourceUri))
            {
                using Stream stream = AssetLoader.Open(resourceUri);
                using StreamReader reader = new(stream);
                string htmlContent = reader.ReadToEnd();
                // The pages set no colours and the web view is transparent, so follow the system theme here.
                // Added after the page's own styles so that these win; link colours are PcmLogger's.
                htmlContent = htmlContent.Replace("</head>", "<style>"
                    + ":root { color-scheme: light dark; } html { background: #fff; color: #000; } a { color: #0B66C3; }"
                    + "@media (prefers-color-scheme: dark) { html { background: #000; color: #fff; } a { color: #6CB0FF; } .status { color: #aaa; } }"
                    + "</style></head>");

                // Not a data: URI, which leaves the in-page contents links dead.
                browser.NavigateToString(htmlContent);
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"Resource not found: {resourceUri}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error loading document: {ex.Message}");
        }
    }
#endif

    private void Border_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            // Don't drag if clicking on a MenuItem or any control within a menu
            if (!IsWithinMenuItem(e.Source as Visual))
            {
                BeginMoveDrag(e);
            }
        }
    }

    private static bool IsWithinMenuItem(Visual? source)
    {
        Visual? current = source;
        while (current != null)
        {
            if (current is MenuItem or Menu)
            {
                return true;
            }
            current = current.GetVisualParent();
        }
        return false;
    }
}