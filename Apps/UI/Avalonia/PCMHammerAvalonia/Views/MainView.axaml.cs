
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using PCMHammerAvalonia.Helpers;
using PCMHammerAvalonia.ViewModels;
using PcmSuite.Base.UI.Views;
using System.ComponentModel;

namespace PCMHammerAvalonia.Views;

public partial class MainView : UserControl
{
    /// <summary>
    /// The live mobile view, so the (Window-less) view model can reach a TopLevel to host overlay
    /// dialogs (e.g. the device picker) on Android. Null on desktop, where a Window owns dialogs.
    /// </summary>
    public static MainView? Current { get; private set; }

    private readonly SelectableTextBlock _resultsLog = CreateLogTextBlock();
    private readonly SelectableTextBlock _debugLog = CreateLogTextBlock();
    private readonly ScrollViewer _resultsScroll;
    private readonly ScrollViewer _debugScroll;
    private MainWindowViewModel? _viewModel;

    public MainView()
    {
        InitializeComponent();
        Current = this;

        // The Results/Debug log views are built in code and hosted in their Border, the same way the
        // Help/Credits views are: a SelectableTextBlock bound inside a ContentPage via XAML does not
        // render on the mobile TabbedPage, but a code-set Border.Child does.
        _resultsScroll = WrapInScroll(_resultsLog);
        _debugScroll = WrapInScroll(_debugLog);
        ResultsViewContainer.Child = _resultsScroll;
        DebugViewContainer.Child = _debugScroll;

        this.DataContextChanged += OnDataContextChanged;

        InitializeDocuments();
    }

    private static SelectableTextBlock CreateLogTextBlock() => new()
    {
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        FontFamily = new Avalonia.Media.FontFamily("Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace"),
        Margin = new Thickness(6),
    };

    private static ScrollViewer WrapInScroll(Control content) => new()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        Content = content,
    };

    private TopLevel? _backTopLevel;
    private bool _isBusyMessageOpen;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _backTopLevel = TopLevel.GetTopLevel(this);
        if (_backTopLevel is not null)
        {
            _backTopLevel.BackRequested += OnBackRequested;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_backTopLevel is not null)
        {
            _backTopLevel.BackRequested -= OnBackRequested;
            _backTopLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    // Closing in the middle of an operation can leave the PCM unusable, so the Android back button is
    // refused while one is running, with the same message as the desktop window (and WinForms).
    private async void OnBackRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsOperationRunning)
        {
            return;
        }

        e.Handled = true;

        // A second press while the message is up must not stack another.
        if (_isBusyMessageOpen)
        {
            return;
        }

        _isBusyMessageOpen = true;
        try
        {
            await Services.AlertPopup.ShowAsync(
                "There is an operation in progress. End this before exiting the app.",
                "PCM Hammer");
        }
        finally
        {
            _isBusyMessageOpen = false;
        }
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            UpdateLogText();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.LogText) or nameof(MainWindowViewModel.DebugLogText))
        {
            Dispatcher.UIThread.Post(UpdateLogText);
        }
    }

    private void UpdateLogText()
    {
        if (_viewModel is null)
        {
            return;
        }

        // Decide BEFORE changing the text whether each log is parked at the bottom. If it is, follow the
        // newest lines as they arrive during a read/write; if the user has scrolled up to read, leave
        // their position alone.
        bool followResults = IsNearBottom(_resultsScroll);
        bool followDebug = IsNearBottom(_debugScroll);

        _resultsLog.Text = _viewModel.LogText;
        _debugLog.Text = _viewModel.DebugLogText;

        // Scroll after the text's layout pass (Background runs once the new extent is measured).
        Dispatcher.UIThread.Post(
            () =>
            {
                if (followResults)
                {
                    _resultsScroll.ScrollToEnd();
                }

                if (followDebug)
                {
                    _debugScroll.ScrollToEnd();
                }
            },
            DispatcherPriority.Background);
    }

    // True when the view is at (or within a line of) the bottom, or there is nothing to scroll yet.
    private static bool IsNearBottom(ScrollViewer scroll)
        => scroll.ScrollBarMaximum.Y <= 0 || scroll.Offset.Y >= scroll.ScrollBarMaximum.Y - 40;

    // Help and Credits are drawn with ordinary controls, as PcmLogger draws its Help, not a web view: Android draws a
    // native web view above everything else, which hid the slide-out menu.
    private void InitializeDocuments()
    {
        MarkdownView help = new();
        help.Render(HelpPages.HelpMarkdown());
        HelpViewContainer.Child = help;

        MarkdownView credits = new();
        credits.Render(HelpPages.CreditsMarkdown());
        CreditsViewContainer.Child = credits;
    }

}