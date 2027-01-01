using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NegiCraftLauncher.Theme;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class DownloadPageView : UserControl
{
    private ScrollViewer? _dlListViewer;
    private ScrollViewer? _dlResListViewer;
    private ScrollViewer? _dlResGridViewer;
    private bool _dlScrollSyncing;
    private DispatcherTimer? _dlScrollIdleTimer;
    private bool _dlResScrollSyncing;
    private DispatcherTimer? _dlResScrollIdleTimer;

    private static readonly RectangleGeometry DlModIconClip = CreateFrozenClip(44, 44, 10);
    private static readonly Dictionary<(int W, int H), RectangleGeometry> DlCardClipCache = new();

    public DownloadPageView()
    {
        InitializeComponent();
    }

    private MainWindow? HostWindow => Window.GetWindow(this) as MainWindow;
    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    public FrameworkElement SortButton => DlSortBtn;
    public FrameworkElement ResSortButton => DlResSortBtn;
    public FrameworkElement ResFilterSourceButton => DlResFilterSourceBtn;
    public FrameworkElement TargetInstButton => DlTargetInstBtn;
    public FrameworkElement TargetWorldButton => DlTargetWorldBtn;

    public void ScrollResToTop()
    {
        _dlResListViewer?.ScrollToTop();
        _dlResGridViewer?.ScrollToTop();
    }

    private ScrollViewer? ActiveResScrollViewer() =>
        Vm?.IsResGridView == true ? _dlResGridViewer : _dlResListViewer;

    private void OnDlListCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Border card && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            if (card.Clip is RectangleGeometry existing &&
                Math.Abs(existing.Rect.Width - e.NewSize.Width) < 0.1 &&
                Math.Abs(existing.Rect.Height - e.NewSize.Height) < 0.1)
            {
                return;
            }
            var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 20, 20);
            clip.Freeze();
            card.Clip = clip;
        }
    }

    private void OnDlListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer) _dlListViewer = viewer;
        if (DlListScrollBar is null) return;
        SyncOverlayScrollBar(DlListScrollBar, ref _dlScrollSyncing, ref _dlScrollIdleTimer, e);
    }

    private void OnDlResScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer)
        {
            if (ReferenceEquals(sender, DlResGridView)) _dlResGridViewer = viewer;
            else if (ReferenceEquals(sender, DlResListView)) _dlResListViewer = viewer;
        }
        if (DlResScrollBar is null) return;
        if (!ReferenceEquals(e.OriginalSource, ActiveResScrollViewer())) return;
        SyncOverlayScrollBar(DlResScrollBar, ref _dlResScrollSyncing, ref _dlResScrollIdleTimer, e);
    }

    private static void SyncOverlayScrollBar(
        ScrollBar bar,
        ref bool syncing,
        ref DispatcherTimer? idleTimer,
        ScrollChangedEventArgs e)
    {
        var max = Math.Max(0, e.ExtentHeight - e.ViewportHeight);
        var vis = e.ExtentHeight > e.ViewportHeight + 0.5 ? Visibility.Visible : Visibility.Collapsed;

        syncing = true;
        if (Math.Abs(bar.Maximum - max) > 0.1) bar.Maximum = max;
        if (Math.Abs(bar.ViewportSize - e.ViewportHeight) > 0.1) bar.ViewportSize = e.ViewportHeight;
        if (Math.Abs(bar.Value - e.VerticalOffset) > 0.1) bar.Value = e.VerticalOffset;
        if (bar.Visibility != vis) bar.Visibility = vis;
        syncing = false;

        if (Math.Abs(e.VerticalChange) > 0.1)
        {
            if (!Negi.GetOn(bar)) Negi.SetOn(bar, true);
            idleTimer ??= CreateScrollIdleTimer(bar);
            idleTimer.Stop();
            idleTimer.Start();
        }
    }

    private static DispatcherTimer CreateScrollIdleTimer(ScrollBar bar)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Negi.SetOn(bar, false);
        };
        return timer;
    }

    private void OnDlListScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_dlScrollSyncing) return;
        _dlListViewer?.ScrollToVerticalOffset(e.NewValue);
    }

    private void OnDlResScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_dlResScrollSyncing) return;
        ActiveResScrollViewer()?.ScrollToVerticalOffset(e.NewValue);
    }

    private void OnDlResSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Vm?.SearchResourcesCommand.Execute(null);
    }

    private void OnDlResFilterBtnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement btn || btn.Tag is not string slot) return;
        HostWindow?.SetResFilterPopTrigger(btn);
        Vm?.ToggleResFilterPopCommand.Execute(slot);
        HostWindow?.RepositionResFilterPop();
    }

    private void OnDlResPageBtnClick(object sender, RoutedEventArgs e)
    {
        ActiveResScrollViewer()?.ScrollToTop();
    }

    private static RectangleGeometry CreateFrozenClip(double width, double height, double radius)
    {
        var geometry = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        geometry.Freeze();
        return geometry;
    }

    private void OnDlResIconSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Border tile || e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        if (Math.Abs(e.NewSize.Width - 44) < 0.1 && Math.Abs(e.NewSize.Height - 44) < 0.1)
        {
            if (!ReferenceEquals(tile.Clip, DlModIconClip)) tile.Clip = DlModIconClip;
            return;
        }
        if (tile.Clip is RectangleGeometry existing &&
            Math.Abs(existing.Rect.Width - e.NewSize.Width) < 0.1 &&
            Math.Abs(existing.Rect.Height - e.NewSize.Height) < 0.1)
        {
            return;
        }
        tile.Clip = CreateFrozenClip(e.NewSize.Width, e.NewSize.Height, 10);
    }

    private void OnDlResCardContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not FrameworkElement el || e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        var key = ((int)Math.Round(e.NewSize.Width * 2), (int)Math.Round(e.NewSize.Height * 2));
        if (!DlCardClipCache.TryGetValue(key, out var clip))
        {
            if (DlCardClipCache.Count > 32) DlCardClipCache.Clear();
            clip = CreateFrozenClip(e.NewSize.Width, e.NewSize.Height, 14);
            DlCardClipCache[key] = clip;
        }
        if (!ReferenceEquals(el.Clip, clip)) el.Clip = clip;
    }
}
