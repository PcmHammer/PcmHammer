using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using PCMLoggerAvalonia.Controls;
using PCMLoggerAvalonia.ViewModels;

namespace PCMLoggerAvalonia.Views;

public partial class MobileMainView : UserControl
{
    private ScrollViewer? _debugScroller;
    private INotifyCollectionChanged? _debugMessages;
    private MonitorChart? _monitorChart;
    private MainWindowViewModel? _monitorVm;

    public MobileMainView()
    {
        InitializeComponent();
        this.DataContextChanged += this.OnDataContextChangedForMonitor;
    }

    private void OnDataContextChangedForMonitor(object? sender, EventArgs e)
    {
        if (_monitorVm != null)
        {
            _monitorVm.PropertyChanged -= this.OnMonitorVmPropertyChanged;
        }

        _monitorVm = this.DataContext as MainWindowViewModel;

        // The view model outlives a screen closed with Back, so the old screen must stop listening to it.
        if (_monitorVm == null && _debugMessages != null)
        {
            _debugMessages.CollectionChanged -= DebugMessages_CollectionChanged;
            _debugMessages = null;
        }

        if (_monitorVm != null)
        {
            _monitorVm.PropertyChanged += this.OnMonitorVmPropertyChanged;
            this.SyncMonitorPickerFromVm();
        }

        ComboBox? picker = this.FindControl<ComboBox>("MonitorPicker");
        if (picker != null)
        {
            picker.SelectionChanged -= this.MonitorPicker_SelectionChanged;
            picker.SelectionChanged += this.MonitorPicker_SelectionChanged;
        }
    }

    private void OnMonitorVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedMonitor))
        {
            this.SyncMonitorPickerFromVm();
        }
    }

    private void SyncMonitorPickerFromVm()
    {
        ComboBox? picker = this.FindControl<ComboBox>("MonitorPicker");
        if (picker == null || _monitorVm == null) return;

        MonitorTab? target = _monitorVm.SelectedMonitor;
        if (!ReferenceEquals(picker.SelectedItem, target))
        {
            picker.SelectedItem = target;
        }
    }

    // Debug, Help and Credits are chosen from the menu, not the bottom row. The one chosen shows as a tab until another
    // is picked, so the row keeps the views used while logging.
    private void ShowPage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Avalonia.Controls.Button { Tag: string name } || this.FindControl<TabItem>(name) is not { } tab)
        {
            return;
        }

        if (name == "CreditsTab" && tab.Content == null)
        {
            var view = new PcmSuite.Base.UI.Views.MarkdownView();
            view.Render(CreditsPage.Markdown());
            tab.Content = view;
        }

        tab.IsVisible = true;
        this.FindControl<TabControl>("PhoneTabs")!.SelectedItem = tab;
        this.FindControl<Avalonia.Controls.Primitives.ToggleButton>("MenuToggle")!.IsChecked = false;
    }

    // Leaving one of those pages takes its tab out of the row again.
    private void PhoneTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // The monitor picker's own selection changes bubble up here too.
        if (sender is not TabControl tabs || !ReferenceEquals(e.Source, tabs))
        {
            return;
        }

        // By the tab's own name, not FindControl: this also runs while the screen is still being built.
        foreach (TabItem tab in tabs.Items.OfType<TabItem>())
        {
            if (tab.Name is "DebugTab" or "HelpTab" or "CreditsTab" && !ReferenceEquals(tabs.SelectedItem, tab))
            {
                tab.IsVisible = false;
            }
        }
    }

    private void MonitorPicker_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_monitorVm == null) return;

        MonitorTab? picked = e.AddedItems.OfType<MonitorTab>().FirstOrDefault();
        if (!ReferenceEquals(_monitorVm.SelectedMonitor, picked))
        {
            _monitorVm.SelectedMonitor = picked;
        }
    }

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

    private void DebugMessages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScrollViewer? scroller = _debugScroller;
        if (scroller == null) return;

        double maxOffset = System.Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        if (scroller.Offset.Y < maxOffset - 24) return;

        this.ScrollDebugToEnd();
    }

    private void ScrollDebugToEnd()
    {
        ScrollViewer? scroller = _debugScroller;
        if (scroller == null) return;

        Dispatcher.UIThread.Post(
            () => scroller.Offset = new Vector(scroller.Offset.X, double.MaxValue),
            DispatcherPriority.Background);
    }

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

    private async void AddGauge_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is MainWindowViewModel vm)
        {
            vm.AddGauge();
        }
    }

    private async void GaugeCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        // Gauge editing requires a Window owner — no-op on mobile for now.
    }

    private async void ClearCodes_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is not MainWindowViewModel vm) return;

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

        if (await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary)
        {
            await vm.ClearTroubleCodesAsync();
        }
    }

    private async void SelectDevice_Click(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is MainWindowViewModel vm)
        {
            await vm.SelectDeviceAsync(TopLevel.GetTopLevel(this));
        }
    }
}
