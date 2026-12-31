using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// Attached sliding active-pill indicator for horizontal or vertical tab / segmented bars.
/// Wraps the host <see cref="Border"/>'s child in a two-layer <see cref="Grid"/> with an
/// animated indicator <see cref="Border"/> rendered behind the buttons, reusing
/// <see cref="MotionTween"/> so motion preferences are respected automatically.
/// </summary>
public static class ActivePillMotion
{
    private static readonly ConditionalWeakTable<Border, Runner> Runners = new();

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(ActivePillMotion), new PropertyMetadata(false, OnEnabledChanged));

    /// <summary>
    /// Automatically set to <c>true</c> on descendant buttons managed by this motion so their
    /// static active background yields cleanly to the shared sliding pill.
    /// </summary>
    public static readonly DependencyProperty ManagedProperty = DependencyProperty.RegisterAttached(
        "Managed", typeof(bool), typeof(ActivePillMotion),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty PillBackgroundProperty = DependencyProperty.RegisterAttached(
        "PillBackground", typeof(Brush), typeof(ActivePillMotion), new PropertyMetadata(null));

    public static readonly DependencyProperty PillBorderBrushProperty = DependencyProperty.RegisterAttached(
        "PillBorderBrush", typeof(Brush), typeof(ActivePillMotion), new PropertyMetadata(null));

    public static readonly DependencyProperty PillBorderThicknessProperty = DependencyProperty.RegisterAttached(
        "PillBorderThickness", typeof(Thickness), typeof(ActivePillMotion), new PropertyMetadata(new Thickness(0)));

    public static readonly DependencyProperty PillCornerRadiusProperty = DependencyProperty.RegisterAttached(
        "PillCornerRadius", typeof(CornerRadius), typeof(ActivePillMotion), new PropertyMetadata(new CornerRadius(7)));

    public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject obj, bool value) => obj.SetValue(EnabledProperty, value);

    public static bool GetManaged(DependencyObject obj) => (bool)obj.GetValue(ManagedProperty);
    public static void SetManaged(DependencyObject obj, bool value) => obj.SetValue(ManagedProperty, value);

    public static Brush? GetPillBackground(DependencyObject obj) => (Brush?)obj.GetValue(PillBackgroundProperty);
    public static void SetPillBackground(DependencyObject obj, Brush? value) => obj.SetValue(PillBackgroundProperty, value);

    public static Brush? GetPillBorderBrush(DependencyObject obj) => (Brush?)obj.GetValue(PillBorderBrushProperty);
    public static void SetPillBorderBrush(DependencyObject obj, Brush? value) => obj.SetValue(PillBorderBrushProperty, value);

    public static Thickness GetPillBorderThickness(DependencyObject obj) => (Thickness)obj.GetValue(PillBorderThicknessProperty);
    public static void SetPillBorderThickness(DependencyObject obj, Thickness value) => obj.SetValue(PillBorderThicknessProperty, value);

    public static CornerRadius GetPillCornerRadius(DependencyObject obj) => (CornerRadius)obj.GetValue(PillCornerRadiusProperty);
    public static void SetPillCornerRadius(DependencyObject obj, CornerRadius value) => obj.SetValue(PillCornerRadiusProperty, value);

    private static void OnEnabledChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        if (obj is not Border host) return;
        if (args.NewValue is true)
        {
            Runners.GetValue(host, static b => new Runner(b)).Attach();
        }
        else if (Runners.TryGetValue(host, out var runner))
        {
            runner.Detach();
        }
    }

    private sealed class Runner
    {
        private readonly Border _host;
        private readonly Border _pill = new()
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0,
        };
        private readonly TranslateTransform _move = new();
        private readonly List<Button> _buttons = new();
        private readonly DependencyPropertyDescriptor _onDesc =
            DependencyPropertyDescriptor.FromProperty(Negi.OnProperty, typeof(Button));

        private Grid? _layerGrid;
        private ScrollViewer? _scroller;
        private MotionTween? _tweenX, _tweenY, _tweenW, _tweenH, _tweenOpacity;
        private Button? _active;
        private bool _attached;
        private bool _hasPosition;

        public Runner(Border host)
        {
            _host = host;
            _pill.RenderTransform = _move;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _host.Loaded += OnLoaded;
            _host.Unloaded += OnUnloaded;
            _host.SizeChanged += OnSizeChanged;
            _host.IsVisibleChanged += OnIsVisibleChanged;
            if (_host.IsLoaded) Initialize();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            CancelTweens();
            UnhookButtons();
            _host.Loaded -= OnLoaded;
            _host.Unloaded -= OnUnloaded;
            _host.SizeChanged -= OnSizeChanged;
            _host.IsVisibleChanged -= OnIsVisibleChanged;
            if (_scroller is not null)
            {
                _scroller.ScrollChanged -= OnScrollChanged;
                _scroller = null;
            }
            SetManaged(_host, false);
        }

        private void OnLoaded(object sender, RoutedEventArgs e) => Initialize();

        private void OnUnloaded(object sender, RoutedEventArgs e) => CancelTweens();

        private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdatePill(animate: false);

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_host.IsVisible)
            {
                _host.Dispatcher.BeginInvoke(() => UpdatePill(animate: false),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(e.HorizontalChange) > 0.1 || Math.Abs(e.VerticalChange) > 0.1)
                UpdatePill(animate: false);
        }

        private void Initialize()
        {
            EnsureLayerGrid();
            SetManaged(_host, true);
            ApplyPillStyle();
            HookButtons();
            _host.Dispatcher.BeginInvoke(() => UpdatePill(animate: false),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void EnsureLayerGrid()
        {
            if (_layerGrid is not null || _host.Child is not { } content) return;

            _host.Child = null;
            var grid = new Grid { ClipToBounds = true };
            grid.Children.Add(_pill);
            grid.Children.Add(content);
            _host.Child = grid;
            _layerGrid = grid;

            if (content is ScrollViewer sv)
            {
                _scroller = sv;
                sv.ScrollChanged += OnScrollChanged;
            }
        }

        private void ApplyPillStyle()
        {
            var bg = GetPillBackground(_host)
                     ?? _host.TryFindResource("GlassSegActiveBrush") as Brush
                     ?? new SolidColorBrush(Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF));
            _pill.Background = bg;
            _pill.BorderBrush = GetPillBorderBrush(_host);
            _pill.BorderThickness = GetPillBorderThickness(_host);
            _pill.CornerRadius = GetPillCornerRadius(_host);
        }

        private void HookButtons()
        {
            UnhookButtons();
            if (_layerGrid is null) return;
            CollectButtons(_layerGrid, _buttons);
            foreach (var btn in _buttons)
            {
                _onDesc.AddValueChanged(btn, OnButtonActiveChanged);
            }
        }

        private void UnhookButtons()
        {
            foreach (var btn in _buttons)
            {
                _onDesc.RemoveValueChanged(btn, OnButtonActiveChanged);
            }
            _buttons.Clear();
        }

        private void OnButtonActiveChanged(object? sender, EventArgs e)
        {
            if (!_attached) return;
            if (sender is Button btn && Negi.GetOn(btn))
            {
                _active = btn;
                UpdatePill(animate: true);
            }
            else if (ReferenceEquals(sender, _active))
            {
                _host.Dispatcher.BeginInvoke(() => UpdatePill(animate: true),
                    System.Windows.Threading.DispatcherPriority.Render);
            }
        }

        private Button? FindActiveButton()
        {
            foreach (var btn in _buttons)
            {
                if (Negi.GetOn(btn) && btn.IsVisible) return btn;
            }
            return null;
        }

        private void UpdatePill(bool animate)
        {
            if (_layerGrid is null || !_host.IsLoaded || !_host.IsVisible) return;

            var target = FindActiveButton();
            _active = target;
            if (target is null || target.ActualWidth <= 0 || target.ActualHeight <= 0)
            {
                CancelTweens();
                _pill.Opacity = 0;
                _hasPosition = false;
                return;
            }

            Point pos;
            try
            {
                pos = target.TranslatePoint(new Point(0, 0), _layerGrid);
            }
            catch
            {
                return;
            }

            var w = target.ActualWidth;
            var h = target.ActualHeight;
            var r = Negi.GetCornerRadius(target);
            if (r.TopLeft > 0 || r.TopRight > 0 || r.BottomLeft > 0 || r.BottomRight > 0)
            {
                _pill.CornerRadius = r;
            }

            var doAnimate = animate && _hasPosition && MotionEngine.Enabled;
            CancelTweens();

            if (!doAnimate)
            {
                _move.X = pos.X;
                _move.Y = pos.Y;
                _pill.Width = w;
                _pill.Height = h;
                _pill.Opacity = 1;
                _hasPosition = true;
                return;
            }

            _hasPosition = true;
            _tweenX = MotionTween.Start(_move, TranslateTransform.XProperty, pos.X, Motion.Base, Motion.Enter);
            _tweenY = MotionTween.Start(_move, TranslateTransform.YProperty, pos.Y, Motion.Base, Motion.Enter);
            _tweenW = MotionTween.Start(_pill, FrameworkElement.WidthProperty, w, Motion.Base, Motion.Enter);
            _tweenH = MotionTween.Start(_pill, FrameworkElement.HeightProperty, h, Motion.Base, Motion.Enter);
            _tweenOpacity = MotionTween.Start(_pill, UIElement.OpacityProperty, 1, Motion.Fast, Motion.Enter);
        }

        private void CancelTweens()
        {
            _tweenX?.Cancel();
            _tweenY?.Cancel();
            _tweenW?.Cancel();
            _tweenH?.Cancel();
            _tweenOpacity?.Cancel();
            _tweenX = _tweenY = _tweenW = _tweenH = _tweenOpacity = null;
        }

        private static void CollectButtons(DependencyObject root, List<Button> output)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Button btn)
                {
                    output.Add(btn);
                    continue;
                }
                CollectButtons(child, output);
            }
        }
    }
}
