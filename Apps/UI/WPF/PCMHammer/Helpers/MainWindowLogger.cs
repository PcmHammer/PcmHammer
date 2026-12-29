using PcmHacking;
using PCMHammer.Viewmodels;
using System.Windows;

namespace PCMHammer.Helpers;

// ILinkLogger: the Results and Debug panes show links (LogListBehaviors.LinkText).
public class MainWindowLogger : ILinkLogger, IDisposable
{
    private readonly MainWindowViewModel _viewModel;

    // The Results and Debug panes batch exactly as the Bus Monitor pane does; one primitive serves
    // all three, as LogListView does in the WinForms app.
    private readonly LogLinesSource _resultsLog = new();
    private readonly LogLinesSource _debugLog = new();

    private bool _isDisposed;

    public MainWindowLogger(MainWindowViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        // Unlike the Bus Monitor, these two collect from startup.
        _resultsLog.Start();
        _debugLog.Start();
    }

    // Events
    public event Action<double, bool>? ProgressBarUpdated;
    public event Action<string>? StatusTextUpdated;

    /// <summary>Bound by the Results pane and read by the log save commands.</summary>
    public LogLinesSource ResultsLog => _resultsLog;

    /// <summary>Bound by the Debug pane and read by the log save commands.</summary>
    public LogLinesSource DebugLog => _debugLog;

    // Fast, non-blocking enqueue. A user message goes into the debug pane too, so the debug log reads
    // as one story; both lines carry the same stamp (Docs/logging.md).
    public void AddUserMessage(string message)
    {
        string line = Stamp() + message;
        _resultsLog.Append(line);
        _debugLog.Append(line);
    }

    public void AddDebugMessage(string message)
    {
        _debugLog.Append(Stamp() + message);
    }

    // The same stamp as the WinForms and Avalonia apps.
    private static string Stamp() => $"[{DateTime.Now:HH:mm:ss.fff}]  ";

    /// <summary>
    /// Force any queued messages into the buffers now instead of waiting for the next timer tick.
    /// Must be called on the UI thread. Used before the logs are saved on shutdown so the saved
    /// files include the most recent lines.
    /// </summary>
    public void Flush()
    {
        _resultsLog.Flush();
        _debugLog.Flush();
    }

    // Status Updates: Safely Dispatch to UI Thread
    public void StatusUpdateActivity(string activity)
    {
        Application.Current.Dispatcher.BeginInvoke(() => _viewModel.StatusText = activity);
    }

    public void StatusUpdateTimeRemaining(string remaining)
    {
        Application.Current.Dispatcher.BeginInvoke(() => _viewModel.TimeRemaining = remaining);
    }

    // Fixed: Marshal event invocations to the UI thread to prevent cross-thread UI exceptions
    public void StatusUpdatePercentDone(string percent)
    {
        Application.Current.Dispatcher.BeginInvoke(() => StatusTextUpdated?.Invoke(percent));
    }

    public void StatusUpdateProgressBar(double percent, bool visible)
    {
        Application.Current.Dispatcher.BeginInvoke(() => ProgressBarUpdated?.Invoke(percent, visible));
    }

    public void StatusUpdateRetryCount(string retries)
    {
        // The library sends the bare count, or an empty string to clear it. The leading token is
        // taken rather than the whole string so an older counted form ("3 Retries") still parses;
        // against that form the plain parse failed and the count never moved off zero.
        string number = (retries ?? string.Empty).Trim().Split(' ')[0];
        if (int.TryParse(number, out int result))
            Application.Current.Dispatcher.BeginInvoke(() => _viewModel.RetryCount = result);
        else if (string.IsNullOrWhiteSpace(retries))
            Application.Current.Dispatcher.BeginInvoke(() => _viewModel.RetryCount = 0);
    }

    public void StatusUpdateTransferRate(double? kbps)
    {
        // Null clears the rate; zero hides it in the status bar.
        Application.Current.Dispatcher.BeginInvoke(() => _viewModel.TransferRate = kbps ?? 0);
    }

    public void StatusUpdateReset()
    {
        // Use synchronous Invoke here so reset state is guaranteed immediately for caller
        Application.Current.Dispatcher.Invoke(() =>
        {
            _viewModel.StatusText = "Ready";
            _viewModel.ProgressPercent = 0;
            _viewModel.RetryCount = 0;
            _viewModel.TransferRate = 0;
            _viewModel.TimeRemaining = string.Empty;
        });
    }

    // Dispose executes a final synchronous flush on the UI thread to prevent data loss on shutdown
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        if (Application.Current != null && Application.Current.Dispatcher != null)
        {
            Application.Current.Dispatcher.Invoke(Flush);
        }
        else
        {
            Flush();
        }

        _resultsLog.Dispose();
        _debugLog.Dispose();
    }
}
