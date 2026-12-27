using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PcmHacking;
using PCMLoggerAvalonia.Controls;
using PCMLoggerAvalonia.ViewModels;

namespace PCMLoggerAvalonia.Views;

public partial class MainView : UserControl
{
    /// <summary>
    /// The live view, so the (Window-less) Android activity can reach a TopLevel to host overlay
    /// dialogs (e.g. permission explanations). Null on desktop, where a Window owns dialogs.
    /// </summary>
    public static MainView? Current { get; private set; }

    // Gauge drag-to-reposition state.
    private GaugeTile? _dragTile;
    private DashboardPanel? _dragPanel;
    private Point _dragStart;
    private double _tileStartLeft;
    private double _tileStartTop;
    private bool _dragging;

    // Auto-scroll state for the Debug tab (follow the tail as lines arrive).
    private ScrollViewer? _debugScroller;
    private INotifyCollectionChanged? _debugMessages;

    // Below this view width (logical px) the fixed-width PID side-pane is hidden so the tab area gets
    // the whole screen. A phone is ~384 logical px wide; a desktop window is well above this.
    private const double NarrowWidthThreshold = 640;

    private MainWindowViewModel? _responsiveVm;

    public MainView()
    {
        InitializeComponent();
        Current = this;

        // Re-evaluate the responsive layout when the view is resized or the view model changes.
        this.SizeChanged += (_, _) => this.UpdateResponsiveLayout();
        this.DataContextChanged += this.OnDataContextChangedForLayout;
    }

    private void OnDataContextChangedForLayout(object? sender, EventArgs e)
    {
        if (_responsiveVm != null)
        {
            _responsiveVm.PropertyChanged -= this.OnResponsiveVmPropertyChanged;
        }

        _responsiveVm = this.DataContext as MainWindowViewModel;
        if (_responsiveVm != null)
        {
            _responsiveVm.PropertyChanged += this.OnResponsiveVmPropertyChanged;

            // The view owns the dialogs (as for Clear Codes), so the view model asks through these.
            _responsiveVm.ConfirmAsync = this.ConfirmDiscardAsync;
            _responsiveVm.ShowMessageAsync = this.ShowMessageDialogAsync;
            _responsiveVm.ConfirmReplaceAsync = this.ConfirmReplaceAsync;
            _responsiveVm.PromptTextAsync = this.PromptTextAsync;
            _responsiveVm.AskSaveRecordingAsync = this.AskSaveRecordingAsync;
        }

        this.UpdateResponsiveLayout();
    }

    private void RecentProfile_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not RecentProfileItem item)
        {
            return;
        }

        // Clear the selection so choosing the same entry again later still counts, then close the list.
        list.SelectedItem = null;
        this.RecentProfilesButton.Flyout?.Hide();

        if (this.DataContext is MainWindowViewModel vm)
        {
            vm.OpenRecentProfileCommand.Execute(item.Path);
        }
    }

    // The dashboard list is rebuilt each time it opens, so a dashboard saved a moment ago is already in it.
    private void DashboardFlyout_Opening(object? sender, EventArgs e)
    {
        if (this.DataContext is MainWindowViewModel vm)
        {
            vm.RefreshDashboardChoices();
        }
    }

    private void DashboardList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not DashboardChoice choice)
        {
            return;
        }

        // Clear the selection so choosing the same entry again later still counts, then close the list.
        list.SelectedItem = null;
        this.DashboardButton.Flyout?.Hide();

        if (this.DataContext is MainWindowViewModel vm)
        {
            vm.OpenDashboardChoiceCommand.Execute(choice);
        }
    }

    /// <summary>Ask for a line of text in a dialog; null when cancelled.</summary>
    private async Task<string?> PromptTextAsync(string title, string message, string initial, IReadOnlyList<string> choices)
    {
        TextBox box = new() { Text = initial };
        StackPanel content = new() { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        content.Children.Add(box);

        // Saved names to pick from, so an existing dashboard is replaced by choosing it, not by retyping its name.
        if (choices.Count > 0)
        {
            content.Children.Add(new TextBlock { Text = "Or pick a saved dashboard to replace:", Opacity = 0.7 });
            ListBox list = new() { ItemsSource = choices, MaxHeight = 160 };
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is string picked)
                {
                    box.Text = picked;
                    box.CaretIndex = picked.Length;
                }
            };
            content.Children.Add(list);
        }

        FAContentDialog dialog = new()
        {
            Title = title,
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Primary,
        };

        // Ready to type over the suggested name.
        box.AttachedToVisualTree += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };

        return await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary
            ? box.Text
            : null;
    }

    /// <summary>Save / Discard / Cancel for a recording that has not been saved: true, false, null.</summary>
    private async Task<bool?> AskSaveRecordingAsync(string message)
    {
        FAContentDialog dialog = new()
        {
            Title = "Unsaved recording",
            Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Discard",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Primary,
        };

        FAContentDialogResult answer = await dialog.ShowAsync(TopLevel.GetTopLevel(this));
        return answer switch
        {
            FAContentDialogResult.Primary => true,
            FAContentDialogResult.Secondary => false,
            _ => null,
        };
    }

    private async Task<bool> ConfirmReplaceAsync(string message)
    {
        FAContentDialog dialog = new()
        {
            Title = "Replace dashboard",
            Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            PrimaryButtonText = "Replace",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close,
        };

        return await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary;
    }

    /// <summary>A plain message with an OK button.</summary>
    private async Task ShowMessageDialogAsync(string title, string message)
    {
        FAContentDialog dialog = new()
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            CloseButtonText = "OK",
            DefaultButton = FAContentDialogButton.Close,
        };

        // TopLevel passed explicitly so this works on a mobile single-view (no owning Window) too.
        await dialog.ShowAsync(TopLevel.GetTopLevel(this));
    }

    private async Task<bool> ConfirmDiscardAsync(string message)
    {
        FAContentDialog dialog = new()
        {
            Title = "Unsaved changes",
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            },
            PrimaryButtonText = "Discard",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close,
        };

        // TopLevel passed explicitly so this works on a mobile single-view (no owning Window) too.
        return await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary;
    }

    private void OnResponsiveVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ShowPids))
        {
            this.UpdateResponsiveLayout();
        }
    }

    // The side pane is shown only when there is room for it AND the user wants PIDs. On a narrow phone
    // it is hidden regardless, so the tabs are not squeezed into a sliver.
    private void UpdateResponsiveLayout()
    {
        if (this.PidPane == null)
        {
            return;
        }

        bool wideEnough = this.Bounds.Width >= NarrowWidthThreshold;
        bool showPids = _responsiveVm?.ShowPids ?? false;
        this.PidPane.IsVisible = wideEnough && showPids;
    }

    // The hosting Window on desktop, or null when this view is a mobile single-view root (no Window to
    // own a modal dialog). Dialog callers guard on null so the desktop path works and mobile does not
    // throw; mobile gets its own non-modal flows later.
    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    // Keep the Debug log scrolled to the newest line, so it stays current without manual scrolling.
    private void DebugScroller_Loaded(object? sender, RoutedEventArgs e)
    {
        _debugScroller = sender as ScrollViewer;

        if (this.DataContext is MainWindowViewModel vm
            && vm.DebugMessages is INotifyCollectionChanged messages
            && !ReferenceEquals(_debugMessages, messages))
        {
            if (_debugMessages != null)
            {
                _debugMessages.CollectionChanged -= DebugMessages_CollectionChanged;
            }

            _debugMessages = messages;
            _debugMessages.CollectionChanged += DebugMessages_CollectionChanged;
        }

        this.ScrollDebugToEnd();
    }

    // Playback keys, like WinForms: arrows step one frame, Home / End jump to the ends, Space plays or pauses.
    private void MonitorChart_KeyDown(object? sender, KeyEventArgs e)
    {
        if (this.DataContext is not MainWindowViewModel vm || !vm.IsPlayback)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                vm.StepPlayback(-1);
                break;
            case Key.Right:
                vm.StepPlayback(1);
                break;
            case Key.Home:
                vm.PlaybackToStartCommand.Execute(null);
                break;
            case Key.End:
                vm.PlaybackToEndCommand.Execute(null);
                break;
            case Key.Space:
                vm.TogglePlaybackCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // Wire the strip chart's drag-zoom / double-click-fit (playback) to the view model.
    private MonitorChart? _monitorChart;
    private void MonitorChart_Loaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not MonitorChart chart || ReferenceEquals(_monitorChart, chart))
        {
            return;
        }

        _monitorChart = chart;
        chart.ZoomRequested += (rightEdge, window) =>
            (this.DataContext as MainWindowViewModel)?.ApplyPlaybackZoom(rightEdge, window);
        chart.ResetZoomRequested += () =>
            (this.DataContext as MainWindowViewModel)?.ResetPlaybackZoom();
    }

    private void DebugMessages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScrollViewer? scroller = _debugScroller;
        if (scroller == null)
        {
            return;
        }

        // Only follow the tail when the view is already at (or within a line of) the bottom - the
        // change fires before the new line lays out, so this reflects where the user was. A user who
        // has scrolled up to read history is left where they are.
        double maxOffset = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        if (scroller.Offset.Y < maxOffset - 24)
        {
            return;
        }

        this.ScrollDebugToEnd();
    }

    private void ScrollDebugToEnd()
    {
        ScrollViewer? scroller = _debugScroller;
        if (scroller == null)
        {
            return;
        }

        // After the new line is laid out (Background priority), pin the view to the bottom.
        Dispatcher.UIThread.Post(
            () => scroller.Offset = new Vector(scroller.Offset.X, double.MaxValue),
            DispatcherPriority.Background);
    }

    private async void AddGauge_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is MainWindowViewModel vm)
        {
            GaugeTile tile = vm.AddGauge();

            // Cancelling the editor cancels the whole Add: the new gauge goes away again.
            if (!await this.EditGaugeAsync(tile))
            {
                vm.RemoveGauge(tile);
            }
        }
    }

    // Clear is confirmed first, like the WinForms tab: the codes are the evidence, and erasing them
    // unseen is how a fault gets diagnosed twice. The dialog lives in the view (as the device/gauge
    // dialogs do); the clear itself is the shared backend, driven by the view model.
    private async void ClearCodes_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        FAContentDialog dialog = new()
        {
            Title = "Clear Trouble Codes",
            Content = new TextBlock
            {
                Text = vm.ClearConfirmationText,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            },
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close,
        };

        // TopLevel passed explicitly so this works on a mobile single-view (no owning Window) too.
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary)
        {
            await vm.ClearTroubleCodesAsync();
        }
    }

#if ANDROID
    // Mobile device picker: list paired Bluetooth adapters (and any USB serial ports) in a content
    // dialog; the chosen one is auto-detected on Connect. FAContentDialog shows in the single-view
    // top-level overlay, so no owning Window is needed.
    private async void SelectDevice_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        // Without the permission Android lists no paired adapters, so ask for it first.
        bool permitted = await vm.EnsureBluetoothPermissionAsync();
        IReadOnlyList<MainWindowViewModel.AndroidDeviceChoice> devices = vm.GetAndroidDevices();

        ListBox list = new()
        {
            ItemsSource = devices.Select(d => d.Display).ToList(),
            MaxHeight = 320,
        };

        FAContentDialog dialog = new()
        {
            Title = "Select OBD2 Device",
            Content = devices.Count > 0
                ? list
                : new TextBlock
                {
                    Text = permitted
                        ? "No paired Bluetooth adapters or serial ports were found. "
                            + "Pair your OBD adapter in Android Settings first, then try again."
                        : "PCM Logger cannot list your Bluetooth adapters without Android's \"Nearby devices\" "
                            + "permission, which was not allowed. Choose Select OBD2 Device again to be asked again.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
            PrimaryButtonText = "Connect",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close,
        };

        // Pass the TopLevel explicitly: on a mobile single-view there is no owning Window, so the
        // parameterless ShowAsync() cannot find an overlay layer and throws (visual is null).
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary
            && list.SelectedIndex >= 0
            && list.SelectedIndex < devices.Count)
        {
            vm.SelectAndroidDevice(devices[list.SelectedIndex]);
        }
    }
#else
    private async void SelectDevice_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        Window? owner = this.OwnerWindow;
        if (owner == null)
        {
            // Mobile single-view: the modal device picker is a desktop flow; a mobile picker comes later.
            return;
        }

        IReadOnlyList<SerialPortInfo> ports = vm.GetSerialPorts();
        IReadOnlyList<string> j2534Devices = vm.GetJ2534Devices();
        DeviceSelectDialog dialog = new(
            ports,
            j2534Devices,
            MainWindowViewModel.IsJ2534Supported,
            vm.UseJ2534,
            vm.SelectedPortName,
            vm.SelectedDeviceType,
            vm.SelectedJ2534Device,
            vm.Enable4x,
            vm.NoInterface,
            vm.IsConnected);
        await dialog.ShowDialog(owner);

        if (dialog.Accepted)
        {
            vm.NoInterface = dialog.NoInterface;
            vm.UseJ2534 = dialog.UseJ2534;
            vm.SelectedPortName = dialog.PortName;
            vm.SelectedDeviceType = dialog.DeviceType;
            vm.SelectedJ2534Device = dialog.J2534DeviceType;
            vm.Enable4x = dialog.Enable4x;
            vm.UpdateDeviceSummary();
            vm.SaveDeviceSelection();
        }
    }
#endif

    // Choose the interface for the auxiliary bus with the same dialog as the PCM's. Desktop only: the dialog and
    // serial enumeration are not built for Android, where the auxiliary bus is not offered.
    private async void SelectAuxiliaryDevice_Click(object? sender, RoutedEventArgs e)
    {
#if !ANDROID
        if (this.DataContext is not MainWindowViewModel vm || this.OwnerWindow is not Window owner)
        {
            return;
        }

        DeviceSelection current = vm.AuxiliarySelection;
        bool none = !current.IsSelected;
        bool j2534 = current.Category == DeviceConstants.DeviceCategoryJ2534;

        // isConnected is false: this dialog's Auto Detect and Test open the auxiliary port, not the PCM's.
        DeviceSelectDialog dialog = new(
            vm.GetSerialPorts(),
            vm.GetJ2534Devices(),
            MainWindowViewModel.IsJ2534Supported,
            j2534,
            string.IsNullOrEmpty(current.SerialPort) ? null : current.SerialPort,
            string.IsNullOrEmpty(current.SerialPortDeviceType) ? null : current.SerialPortDeviceType,
            string.IsNullOrEmpty(current.J2534DeviceType) ? null : current.J2534DeviceType,
            false,
            none,
            false);
        dialog.ConfigureForAuxiliary(string.IsNullOrEmpty(current.SerialPortDeviceType) ? null : current.SerialPortDeviceType);
        await dialog.ShowDialog(owner);

        if (!dialog.Accepted)
        {
            return;
        }

        DeviceSelection chosen = dialog.NoInterface
            ? DeviceSelection.None
            : dialog.UseJ2534
                ? new DeviceSelection(DeviceConstants.DeviceCategoryJ2534, dialog.J2534DeviceType, string.Empty, string.Empty)
                : new DeviceSelection(DeviceConstants.DeviceCategorySerial, string.Empty, dialog.PortName, dialog.DeviceType);

        await vm.ChooseAuxiliaryDeviceAsync(chosen);
#else
        await System.Threading.Tasks.Task.CompletedTask;
#endif
    }

    /// <summary>Open the gauge editor. True when the user pressed OK, false when they cancelled (or closed
    /// the window). Where there is no window to host the dialog (a phone) nothing can be edited, and the
    /// answer is true so the caller keeps the gauge.</summary>
    private async Task<bool> EditGaugeAsync(GaugeTile tile)
    {
        MainWindowViewModel? vm = this.DataContext as MainWindowViewModel;
        List<ParameterOption> options = vm?.AvailableParameters.ToList() ?? new List<ParameterOption>();

        bool accepted = true;
        Window? owner = this.OwnerWindow;
        if (owner != null)
        {
            GaugeEditDialog dialog = new(tile, options);
            await dialog.ShowDialog(owner);
            accepted = dialog.Accepted;
        }

        // The parameter may have changed; re-point the feed.
        vm?.ReindexGauges();
        return accepted;
    }

    private async void GaugeCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control control && control.DataContext is GaugeTile tile)
        {
            await this.EditGaugeAsync(tile);
        }
    }

    // Right-click a gauge: Edit / Remove menu. Left-press starts a drag-to-reposition (double-click
    // still edits, since a drag only begins once the pointer actually moves).
    private void GaugeCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not GaugeTile tile)
        {
            return;
        }

        PointerPointProperties props = e.GetCurrentPoint(control).Properties;

        if (props.IsRightButtonPressed)
        {
            MenuFlyout flyout = new();

            MenuItem edit = new() { Header = "Edit gauge…" };
            edit.Click += async (_, _) => await this.EditGaugeAsync(tile);

            // Detach it from its parameter without removing it, as WinForms' Unbind does. Nothing to do
            // for a gauge that has no parameter.
            MenuItem unbind = new()
            {
                Header = "Unbind gauge",
                IsEnabled = !string.IsNullOrEmpty(tile.ParameterId),
            };
            unbind.Click += (_, _) => (this.DataContext as MainWindowViewModel)?.UnbindGauge(tile);

            MenuItem remove = new() { Header = "Remove gauge" };
            remove.Click += (_, _) => (this.DataContext as MainWindowViewModel)?.RemoveGauge(tile);

            flyout.Items.Add(edit);
            flyout.Items.Add(unbind);
            flyout.Items.Add(remove);
            flyout.ShowAt(control, showAtPointer: true);
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed)
        {
            _dragPanel = control.FindAncestorOfType<DashboardPanel>();
            if (_dragPanel != null)
            {
                _dragTile = tile;
                _dragStart = e.GetPosition(_dragPanel);
                _tileStartLeft = tile.Left;
                _tileStartTop = tile.Top;
                _dragging = false;
            }
        }
    }

    private void GaugeCard_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTile == null || _dragPanel == null)
        {
            return;
        }

        if (!e.GetCurrentPoint(_dragPanel).Properties.IsLeftButtonPressed)
        {
            this.EndGaugeDrag();
            return;
        }

        Point pos = e.GetPosition(_dragPanel);
        double dx = pos.X - _dragStart.X;
        double dy = pos.Y - _dragStart.Y;

        if (!_dragging && (Math.Abs(dx) + Math.Abs(dy)) < 4)
        {
            return;
        }

        double w = _dragPanel.Bounds.Width;
        double h = _dragPanel.Bounds.Height;
        if (w < 1 || h < 1)
        {
            return;
        }

        _dragging = true;
        _dragTile.Left = Math.Max(0, Math.Min(1 - _dragTile.RelWidth, _tileStartLeft + (dx / w)));
        _dragTile.Top = Math.Max(0, Math.Min(1 - _dragTile.RelHeight, _tileStartTop + (dy / h)));
        _dragPanel.InvalidateArrange();
    }

    private void GaugeCard_PointerReleased(object? sender, PointerReleasedEventArgs e) => this.EndGaugeDrag();

    private void EndGaugeDrag()
    {
        bool moved = _dragging;
        _dragTile = null;
        _dragPanel = null;
        _dragging = false;

        // Moving a gauge changes the dashboard, so the unsaved-changes check should now notice it.
        if (moved && this.DataContext is MainWindowViewModel vm)
        {
            vm.RefreshDashboardModified();
        }
    }
}
