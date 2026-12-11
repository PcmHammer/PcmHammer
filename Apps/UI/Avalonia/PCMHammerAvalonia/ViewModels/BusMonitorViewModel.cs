using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PCMHammerAvalonia.ViewModels;

/// <summary>
/// Passively shows raw VPW or CAN traffic. Ports the Uno bus monitor; the capture itself is the shared
/// <see cref="BusMonitor"/>, this only drives it and displays the lines.
/// </summary>
public partial class BusMonitorViewModel : ObservableObject
{
    // A large PCM read is ~500k frames. When the capture can be saved (desktop), keep as many as WinForms
    // does so the whole capture survives; otherwise keep only what is shown. The text box shows just the
    // newest DisplayLines, because painting a million lines as text would be far too slow.
    private const int SavedCaptureMaxLines = 1_000_000;
    private const int DisplayLines = 5000;

    private readonly Vehicle _vehicle;
    private readonly ILogger _logger;
    private readonly List<string> _lines = new();
    private readonly Func<string, string, Task>? _saveLog;
    private readonly int _maxLines;
    private readonly object _linesLock = new();
    private readonly DispatcherTimer _refreshTimer;
    private bool _dirty;
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    public partial string Traffic { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Stopped.";

    [ObservableProperty]
    public partial string CanFilter { get; set; } = BusMonitor.DefaultCanFilter;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartStopCommand))]
    [NotifyPropertyChangedFor(nameof(StartStopText))]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    [NotifyPropertyChangedFor(nameof(CanFilterEnabled))]
    public partial bool IsRunning { get; set; }

    /// <summary>Which bus to watch: false is VPW, true is CAN.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseVpw))]
    [NotifyPropertyChangedFor(nameof(CanFilterEnabled))]
    public partial bool UseCan { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFilterEnabled))]
    public partial bool CanBusAvailable { get; set; } = true;

    [ObservableProperty]
    public partial bool VpwBusAvailable { get; set; } = true;

    public bool UseVpw
    {
        get => !UseCan;
        set => UseCan = !value;
    }

    /// <summary>True when this host can save the capture (the desktop window); the button is hidden otherwise.</summary>
    public bool IsSaveAvailable => _saveLog != null;

    public bool IsStopped => !IsRunning;
    public string StartStopText => IsRunning ? "Stop" : "Start";
    public bool CanFilterEnabled => UseCan && !IsRunning;

    public event Action? RequestClose;

    /// <param name="saveLog">Saves the capture as a log file: called with a log name and the text. Null where
    /// saving is not offered (Android).</param>
    public BusMonitorViewModel(Vehicle vehicle, ILogger logger, Func<string, string, Task>? saveLog = null)
    {
        _vehicle = vehicle;
        _logger = logger;
        _saveLog = saveLog;
        _maxLines = saveLog != null ? SavedCaptureMaxLines : DisplayLines;

        // Frames arrive far faster than the screen needs them. Batch the text updates on a timer
        // instead of pushing the whole buffer to the UI for every frame.
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _refreshTimer.Tick += (_, _) => FlushTraffic();
        _refreshTimer.Start();

        RefreshCapability();
    }

    // Parameterless constructor for the XAML previewer.
    public BusMonitorViewModel()
    {
        _vehicle = null!;
        _logger = null!;
        _maxLines = DisplayLines;
        _refreshTimer = new DispatcherTimer();
    }

    /// <summary>
    /// Find which buses this interface can watch and keep the selection on one. An unusable bus looks
    /// identical to a silent one otherwise.
    /// </summary>
    private void RefreshCapability()
    {
        IReadOnlyList<BusProtocol> supported = _vehicle.MonitorableProtocols;
        bool vpw = supported.Contains(BusProtocol.VPW);
        bool can = supported.Contains(BusProtocol.Can500k);

        VpwBusAvailable = vpw;
        CanBusAvailable = can;

        if (!vpw && can) UseCan = true;
        else if (!can && UseCan) UseCan = false;

        if (!vpw && !can) StatusText = "This interface cannot monitor either bus.";
    }

    // Deliberately synchronous. An async command's button is disabled while its handler runs, and this
    // is the same button that has to stop the capture, so the capture is started without being awaited.
    // RunAsync handles its own exceptions.
    [RelayCommand]
    private void StartStop()
    {
        if (IsRunning)
        {
            _cts?.Cancel();
            return;
        }

        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        BusProtocol protocol = UseCan ? BusProtocol.Can500k : BusProtocol.VPW;
        IReadOnlyCollection<uint>? canIds = UseCan ? BusMonitor.ParseCanIds(CanFilter) : null;

        // The 4X rule and its wording live in the library; this only shows the result.
        if (protocol == BusProtocol.VPW)
        {
            switch (BusMonitor.CheckVPWReadiness(_vehicle, out string readiness))
            {
                case VPWMonitorReadiness.NoFourXSupport:
                    _logger.AddUserMessage("Bus monitor: " + readiness);
                    break;

                case VPWMonitorReadiness.FourXDisabled:
                    // A pop-up, as in WinForms: a status line is easy to miss and the monitor just does not start.
                    await AlertPopup.ShowAsync(readiness, "Bus Monitor");
                    return;
            }
        }

        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        IsRunning = true;
        StatusText = $"Monitoring {protocol}...";
        _logger.AddUserMessage("Bus monitor started on " + protocol + ".");

        try
        {
            BusMonitor monitor = _vehicle.CreateBusMonitor();
            await Task.Run(() => monitor.RunAsync(protocol, canIds, AppendLine, token));
            StatusText = "Stopped.";
        }
        catch (OperationCanceledException)
        {
            // Stop was clicked; not an error.
            StatusText = "Stopped.";
        }
        catch (Exception exception)
        {
            _logger.AddUserMessage("Bus monitor error: " + exception.Message);
            _logger.AddDebugMessage(exception.ToString());
            StatusText = "Bus monitor error: " + exception.Message;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsRunning = false;
            FlushTraffic();
            _logger.AddUserMessage("Bus monitor stopped.");
        }
    }

    /// <summary>Called on the capture thread for every frame, so it only queues.</summary>
    private void AppendLine(string line)
    {
        lock (_linesLock)
        {
            _lines.Add(line);

            // Drop the oldest tenth at a time once past the cap, so trimming is not done for every frame.
            if (_lines.Count > _maxLines + _maxLines / 10)
            {
                _lines.RemoveRange(0, _lines.Count - _maxLines);
            }

            _dirty = true;
        }
    }

    private void FlushTraffic()
    {
        string text;
        lock (_linesLock)
        {
            if (!_dirty) return;
            _dirty = false;
            int skip = Math.Max(0, _lines.Count - DisplayLines);
            text = string.Join(Environment.NewLine, _lines.Skip(skip));
        }

        Traffic = text;
    }

    [RelayCommand]
    private void Clear()
    {
        lock (_linesLock)
        {
            _lines.Clear();
            _dirty = true;
        }

        FlushTraffic();
    }

    /// <summary>Saves the whole capture (not just the lines shown), as File > Save > Bus Monitor does in WinForms.</summary>
    [RelayCommand]
    private async Task Save()
    {
        if (_saveLog == null) return;

        string text;
        lock (_linesLock)
        {
            text = string.Join(Environment.NewLine, _lines);
        }

        await _saveLog("BusMonitor", text);
    }

    [RelayCommand]
    private void Close()
    {
        Stop();
        RequestClose?.Invoke();
    }

    /// <summary>Stops any capture and the refresh timer. Safe to call more than once.</summary>
    public void Stop()
    {
        _cts?.Cancel();
        _refreshTimer.Stop();
    }
}
