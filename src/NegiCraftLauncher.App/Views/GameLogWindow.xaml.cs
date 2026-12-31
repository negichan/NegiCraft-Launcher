using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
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

    private static readonly Brush SolidShellBrush = FreezeBrush(0xFF, 0x18, 0x18, 0x1D);
    private static readonly Brush SolidSurfaceBrush = FreezeBrush(0xFF, 0x0E, 0x0E, 0x12);
    private static readonly Brush SolidPillBrush = FreezeBrush(0x0D, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SolidBorderBrush = FreezeBrush(0x1C, 0xFF, 0xFF, 0xFF);

    private static readonly Brush GlassSurfaceBrush = FreezeBrush(0x94, 0x0B, 0x0B, 0x10);
    private static readonly Brush GlassPillBrush = FreezeBrush(0x52, 0x0E, 0x0E, 0x12);
    private static readonly Brush GlassBorderBrush = FreezeBrush(0x22, 0xFF, 0xFF, 0xFF);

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
            if (WindowShell.OpacityMask is not null) WindowShell.OpacityMask = null;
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

        // 透明窗模式下改用 8-bit alpha OpacityMask，真正把壁纸/暗罩裁进圆角并保持平滑抗锯齿。
        var rect = new Rect(0, 0, width, height);
        var geom = new RectangleGeometry(rect, r, r);
        geom.Freeze();
        var drawing = new GeometryDrawing(Brushes.Black, null, geom);
        drawing.Freeze();
        var mask = new DrawingBrush(drawing)
        {
            Stretch = Stretch.None,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = rect,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = rect,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
        };
        mask.Freeze();
        WindowShell.OpacityMask = mask;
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
        try
        {
            if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(customPath, UriKind.Absolute);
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
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void OnLogCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            Dispatcher.BeginInvoke(ScrollToEnd);
        }
    }

    private void ScrollToEnd()
    {
        if (LogListBox.Items.Count > 0)
        {
            LogListBox.ScrollIntoView(LogListBox.Items[^1]);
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
