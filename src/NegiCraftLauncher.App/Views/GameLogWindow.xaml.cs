using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class GameLogWindow : Window
{
    private INotifyCollectionChanged? _subscribedCollection;
    private MainWindowViewModel? _vm;
    private double _lastMaskWidth;
    private double _lastMaskHeight;
    private double _lastMaskRadius = -1;
    private const double ShellCornerRadius = 16;
    private const int SelectAllHintThreshold = 200;
    private bool _selectAllHintDismissed;

    private static readonly Brush SolidShellBrush = FreezeBrush(0xFF, 0x18, 0x18, 0x1D);
    private static readonly Brush SolidSurfaceBrush = FreezeBrush(0xFF, 0x0E, 0x0E, 0x12);
    private static readonly Brush SolidPillBrush = FreezeBrush(0x0D, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SolidBorderBrush = FreezeBrush(0x1C, 0xFF, 0xFF, 0xFF);

    private static readonly Brush GlassSurfaceBrush = FreezeBrush(0x94, 0x0B, 0x0B, 0x10);
    private static readonly Brush GlassPillBrush = FreezeBrush(0x52, 0x0E, 0x0E, 0x12);
    private static readonly Brush GlassBorderBrush = FreezeBrush(0x22, 0xFF, 0xFF, 0xFF);

    private static readonly Brush TimeBrush = FreezeBrush(0xFF, 0x71, 0x71, 0x7A);
    private static readonly Brush InfoBrush = FreezeBrush(0xFF, 0xE4, 0xE4, 0xE7);
    private static readonly Brush WarnBrush = FreezeBrush(0xFF, 0xFC, 0xD3, 0x4D);
    private static readonly Brush ErrorBrush = FreezeBrush(0xFF, 0xFD, 0xA4, 0xAF);
    private double _maxLineWidth;
    private double _appliedPageWidth;
    private ScrollViewer? _logScrollViewer;

    public GameLogWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnClosed;
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnLogSettingsClick(object sender, RoutedEventArgs e) =>
        LogSettingsPopup.IsOpen = !LogSettingsPopup.IsOpen;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        ToggleMaximize();

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnWindowShellSizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyShellClip(e.NewSize.Width, e.NewSize.Height);

    private void ApplyShellClip(double width, double height)
    {
        var r = WindowState == WindowState.Maximized ? 0 : ShellCornerRadius;
        if (r <= 0 || width <= 0 || height <= 0)
        {
            if (WindowShell.Clip is not null) WindowShell.Clip = null;
            _lastMaskWidth = 0;
            _lastMaskHeight = 0;
            _lastMaskRadius = 0;
            return;
        }

        if (Math.Abs(_lastMaskWidth - width) < 0.1 &&
            Math.Abs(_lastMaskHeight - height) < 0.1 &&
            Math.Abs(_lastMaskRadius - r) < 0.1)
        {
            return;
        }

        // 用几何 Clip 裁圆角，避免整窗 OpacityMask 强制整棵子树离屏光栅化。
        var geom = new RectangleGeometry(new Rect(0, 0, width, height), r, r);
        geom.Freeze();
        WindowShell.Clip = geom;
        _lastMaskWidth = width;
        _lastMaskHeight = height;
        _lastMaskRadius = r;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            RootHost.Margin = new Thickness(0);
            WindowShadow.Visibility = Visibility.Collapsed;
            WindowShell.CornerRadius = new CornerRadius(0);
            WindowBorderOverlay.CornerRadius = new CornerRadius(0);
            WindowBorderOverlay.BorderThickness = new Thickness(0);
            MaxGlyph.Data = Geometry.Parse("M 0.5,2.5 L 7.5,2.5 L 7.5,9.5 L 0.5,9.5 Z M 2.5,2.5 L 2.5,0.5 L 9.5,0.5 L 9.5,7.5 L 7.5,7.5");
        }
        else
        {
            RootHost.Margin = new Thickness(14);
            WindowShadow.Visibility = Visibility.Visible;
            WindowShell.CornerRadius = new CornerRadius(ShellCornerRadius);
            WindowBorderOverlay.CornerRadius = new CornerRadius(ShellCornerRadius);
            WindowBorderOverlay.BorderThickness = new Thickness(1);
            MaxGlyph.Data = Geometry.Parse("M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z");
        }
        ApplyShellClip(WindowShell.ActualWidth, WindowShell.ActualHeight);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedCollection is not null)
        {
            _subscribedCollection.CollectionChanged -= OnLogCollectionChanged;
            _subscribedCollection = null;
        }

        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }

        if (DataContext is MainWindowViewModel vm)
        {
            _vm = vm;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _subscribedCollection = vm.FilteredGameLogLines;
            _subscribedCollection.CollectionChanged += OnLogCollectionChanged;
            ApplyWallpaperAppearance();
            RebuildLogDocument();
            ScrollToEnd();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.LogWindowUseWallpaper) or
            nameof(MainWindowViewModel.CustomBackgroundPath))
        {
            Dispatcher.BeginInvoke(ApplyWallpaperAppearance);
        }
    }

    private void ApplyWallpaperAppearance()
    {
        var useWallpaper = _vm?.LogWindowUseWallpaper == true;
        if (useWallpaper)
        {
            var source = LoadWallpaperSource(_vm?.LogWindowWallpaperPath);
            if (source is not null)
            {
                WallpaperImage.Source = source;
                WallpaperLayer.Visibility = Visibility.Visible;
                WindowShell.Background = Brushes.Black;
                FilterGroupBorder.Background = GlassPillBrush;
                FilterGroupBorder.BorderBrush = GlassBorderBrush;
                ActionGroupBorder.Background = GlassPillBrush;
                ActionGroupBorder.BorderBrush = GlassBorderBrush;
                LogSurfaceBorder.Background = GlassSurfaceBrush;
                LogSurfaceBorder.BorderBrush = GlassBorderBrush;
                return;
            }
        }

        WallpaperLayer.Visibility = Visibility.Collapsed;
        WallpaperImage.Source = null;
        WindowShell.Background = SolidShellBrush;
        FilterGroupBorder.Background = SolidPillBrush;
        FilterGroupBorder.BorderBrush = SolidBorderBrush;
        ActionGroupBorder.Background = SolidPillBrush;
        ActionGroupBorder.BorderBrush = SolidBorderBrush;
        LogSurfaceBorder.Background = SolidSurfaceBrush;
        LogSurfaceBorder.BorderBrush = SolidBorderBrush;
    }

    private static ImageSource? LoadWallpaperSource(string? customPath)
    {
        const int maxLongEdge = MainWindowViewModel.BackgroundMaxLongEdge;
        try
        {
            if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            {
                var uri = new Uri(customPath, UriKind.Absolute);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                ApplyDecodeCap(bmp, BitmapFrame.Create(uri, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None), maxLongEdge);
                bmp.UriSource = uri;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
        catch
        {
            // Fall back to the embedded default wallpaper.
        }

        try
        {
            using var stream = typeof(DefaultWallpaper).Assembly.GetManifestResourceStream("default_wallpaper.jpg");
            if (stream is null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            ms.Position = 0;
            var meta = BitmapFrame.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            ApplyDecodeCap(bmp, meta, maxLongEdge);
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static void ApplyDecodeCap(BitmapImage target, BitmapSource meta, int maxLongEdge)
    {
        var w = meta.PixelWidth;
        var h = meta.PixelHeight;
        if (w <= 0 || h <= 0 || Math.Max(w, h) <= maxLongEdge) return;
        // 只设置较长边，保持原始宽高比不变形。
        if (w >= h) target.DecodePixelWidth = maxLongEdge;
        else target.DecodePixelHeight = maxLongEdge;
    }

    private void OnLogCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
            {
                var stickToBottom = IsNearBottom();
                var widthGrew = false;
                LogRichTextBox.BeginChange();
                try
                {
                    foreach (var item in e.NewItems)
                    {
                        if (item is GameLogLineModel line)
                        {
                            if (AppendLogParagraph(line)) widthGrew = true;
                        }
                    }
                    if (widthGrew) UpdateDocumentPageWidth();
                }
                finally
                {
                    LogRichTextBox.EndChange();
                }

                if (stickToBottom)
                {
                    ScrollToEnd();
                }
                return;
            }

            RebuildLogDocument();
        });
    }

    private void RebuildLogDocument()
    {
        _maxLineWidth = 0;
        _appliedPageWidth = 0;
        Block? lastErrorBlock = null;
        LogRichTextBox.BeginChange();
        try
        {
            LogDocument.Blocks.Clear();
            if (_vm is not null)
            {
                foreach (var line in _vm.FilteredGameLogLines)
                {
                    AppendLogParagraph(line);
                    if (line.Level == "ERROR")
                        lastErrorBlock = LogDocument.Blocks.LastBlock;
                }
            }
            UpdateDocumentPageWidth();
        }
        finally
        {
            LogRichTextBox.EndChange();
        }
        if (lastErrorBlock is not null)
            lastErrorBlock.BringIntoView();
        else
            ScrollToEnd();
    }

    private bool AppendLogParagraph(GameLogLineModel line)
    {
        var p = new Paragraph
        {
            Margin = new Thickness(0, 1, 0, 1),
            LineHeight = 17,
        };
        p.Inlines.Add(new Run($"{line.TimeText}  ") { Foreground = TimeBrush });
        p.Inlines.Add(new Run(line.Text)
        {
            Foreground = line.IsError ? ErrorBrush : line.IsWarn ? WarnBrush : InfoBrush,
        });
        LogDocument.Blocks.Add(p);

        var width = EstimateLineWidth(line.TimeText.Length + 2, line.Text);
        if (width > _maxLineWidth)
        {
            _maxLineWidth = width;
            return true;
        }
        return false;
    }

    private static double EstimateLineWidth(int prefixChars, string text)
    {
        var cols = prefixChars;
        foreach (var ch in text)
        {
            cols += ch > 0x7F ? 2 : 1;
        }
        return cols * 7.0 + 36;
    }

    private void UpdateDocumentPageWidth()
    {
        var viewport = Math.Max(0, LogRichTextBox.ActualWidth - 28);
        var target = Math.Max(viewport, _maxLineWidth);
        if (target > 0 && Math.Abs(target - _appliedPageWidth) > 1.0)
        {
            _appliedPageWidth = target;
            LogDocument.PageWidth = target;
        }
    }

    private void OnLogRichTextBoxSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateDocumentPageWidth();

    private void OnLogSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (IsWholeDocumentSelected())
        {
            if (!_selectAllHintDismissed)
            {
                SelectAllHintBanner.Visibility = Visibility.Visible;
            }
            return;
        }

        _selectAllHintDismissed = false;
        SelectAllHintBanner.Visibility = Visibility.Collapsed;
    }

    private bool IsWholeDocumentSelected()
    {
        if (LogDocument.Blocks.Count < SelectAllHintThreshold) return false;
        var sel = LogRichTextBox.Selection;
        if (sel.IsEmpty) return false;
        var startLimit = LogDocument.ContentStart.GetPositionAtOffset(2);
        var endLimit = LogDocument.ContentEnd.GetPositionAtOffset(-2);
        if (startLimit is null || endLimit is null) return false;
        return sel.Start.CompareTo(startLimit) <= 0 && sel.End.CompareTo(endLimit) >= 0;
    }

    private void OnSelectAllCopyClick(object sender, RoutedEventArgs e)
    {
        _vm?.CopyGameLogCommand.Execute(null);
        // 复制后取消全选高亮，避免后续滚动继续卡顿。
        LogRichTextBox.Selection.Select(LogDocument.ContentEnd, LogDocument.ContentEnd);
        _selectAllHintDismissed = false;
        SelectAllHintBanner.Visibility = Visibility.Collapsed;
    }

    private void OnDismissSelectAllHintClick(object sender, RoutedEventArgs e)
    {
        _selectAllHintDismissed = true;
        SelectAllHintBanner.Visibility = Visibility.Collapsed;
    }

    private ScrollViewer? GetLogScrollViewer()
    {
        _logScrollViewer ??= LogRichTextBox.Template?.FindName("PART_ContentHost", LogRichTextBox) as ScrollViewer;
        return _logScrollViewer;
    }

    private bool IsNearBottom()
    {
        var sv = GetLogScrollViewer();
        if (sv is null) return true;
        return sv.VerticalOffset >= sv.ScrollableHeight - 24;
    }

    private void ScrollToEnd()
    {
        if (LogDocument.Blocks.Count > 0)
        {
            LogRichTextBox.ScrollToEnd();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_subscribedCollection is not null)
        {
            _subscribedCollection.CollectionChanged -= OnLogCollectionChanged;
            _subscribedCollection = null;
        }

        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }
    }

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
