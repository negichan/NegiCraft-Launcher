using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class CrashDialogWindow : Window
{
    private const double ShellCornerRadius = 16;
    private double _lastMaskWidth;
    private double _lastMaskHeight;
    private MainWindowViewModel? _vm;

    public CrashDialogWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnClosed;
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }

        if (DataContext is MainWindowViewModel vm)
        {
            _vm = vm;
            _vm.PropertyChanged += OnVmPropertyChanged;
            UpdateWindowTitle();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.CrashDialogCategory) or
            nameof(MainWindowViewModel.CrashDialogCategoryAccent))
        {
            UpdateWindowTitle();
        }
    }

    private void UpdateWindowTitle()
    {
        if (_vm is null) return;
        var headline = $"{_vm.CrashDialogCategory}{_vm.CrashDialogCategoryAccent}".Trim();
        Title = string.IsNullOrWhiteSpace(headline) ? "NegiCraft Launcher" : headline;
    }

    private void OnWindowShellSizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyShellClip(e.NewSize.Width, e.NewSize.Height);

    private void ApplyShellClip(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        if (Math.Abs(_lastMaskWidth - width) < 0.1 && Math.Abs(_lastMaskHeight - height) < 0.1)
            return;

        var rect = new Rect(0, 0, width, height);
        var geom = new RectangleGeometry(rect, ShellCornerRadius, ShellCornerRadius);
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
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }
    }
}
