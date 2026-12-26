using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using NegiCraftLauncher.Icons;

namespace NegiCraftLauncher.Pet;

/// <summary>
/// 全屏透明选点遮罩：点哪就把哪当成桌宠的导航目标。
/// 按住 Ctrl 可以连续点多个途经点而不退出。
/// </summary>
public class CoordPickOverlayWindow : Window
{
    /// <summary>回调参数是**物理像素**屏幕坐标，第二项表示"按住 Ctrl 的连续选点模式"。</summary>
    private readonly Action<Point, bool> _onWaypoint;
    private readonly Canvas _canvas;
    private readonly TextBlock _hintTextBlock;
    private readonly Ellipse _cursorRing;
    private readonly List<Point> _visualPoints = new();
    private int _waypointCounter;
    private bool _hasHandled;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int VK_CONTROL = 0x11;

    private static readonly SolidColorBrush ScrimBackground = Freeze(new SolidColorBrush(Color.FromArgb(0x16, 0x06, 0x08, 0x0A)));
    private static readonly SolidColorBrush HintForeground = Freeze(new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush HintSecondary = Freeze(new SolidColorBrush(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush HintBackground = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x10, 0x16, 0x18)));
    private static readonly SolidColorBrush HintBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush KeycapBg = Freeze(new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush KeycapBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)));
    private static readonly SolidColorBrush LineStroke = Freeze(new SolidColorBrush(Color.FromArgb(0xB3, 0x38, 0xBD, 0xF8)));
    private static readonly SolidColorBrush BadgeBackground = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x10, 0x16, 0x18)));
    private static readonly SolidColorBrush RingFill = Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0x38, 0xBD, 0xF8)));
    private static readonly SolidColorBrush ShadowFill = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0x00, 0x00)));

    private static T Freeze<T>(T brush) where T : Freezable
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    public CoordPickOverlayWindow(Action<Point> onSinglePicked)
        : this((pt, _) => onSinglePicked(pt))
    {
    }

    public CoordPickOverlayWindow(Action<Point, bool> onWaypoint)
    {
        _onWaypoint = onWaypoint;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = ScrimBackground;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Cursor = Cursors.Cross;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        FocusVisualStyle = null;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        if (Width <= 0 || Height <= 0)
        {
            Width = 1920;
            Height = 1080;
        }

        var root = new Grid { Background = Brushes.Transparent };

        _canvas = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
        _cursorRing = new Ellipse
        {
            Width = 22,
            Height = 22,
            Fill = RingFill,
            Stroke = AccentBrush,
            StrokeThickness = 1.5,
            Opacity = 0.85,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_cursorRing);
        root.Children.Add(_canvas);

        // 顶部深色磨砂玻璃提示胶囊（兄弟层投影，无黑角）
        var hintHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 44, 0, 0),
            IsHitTestVisible = false,
        };

        hintHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = ShadowFill,
            Margin = new Thickness(4, 8, 4, -2),
            Effect = new BlurEffect { Radius = 18 },
        });

        var hintRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        hintRow.Children.Add(new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = RingFill,
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new MaterialIcon
            {
                Kind = MaterialIconKind.CrosshairsGps,
                Width = 14,
                Height = 14,
                Foreground = AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });

        _hintTextBlock = new TextBlock
        {
            Text = "左键设定目标",
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Foreground = HintForeground,
            VerticalAlignment = VerticalAlignment.Center,
        };
        hintRow.Children.Add(_hintTextBlock);

        hintRow.Children.Add(CreateSeparatorDot());
        hintRow.Children.Add(CreateHintText("按住 "));
        hintRow.Children.Add(CreateKeycap("Ctrl"));
        hintRow.Children.Add(CreateHintText(" 连续添加"));
        hintRow.Children.Add(CreateSeparatorDot());
        hintRow.Children.Add(CreateKeycap("ESC"));
        hintRow.Children.Add(CreateHintText(" 或右键退出"));

        hintHost.Children.Add(new Border
        {
            Background = HintBackground,
            BorderBrush = HintBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 9, 16, 9),
            Child = hintRow,
        });

        root.Children.Add(hintHost);
        Content = root;

        MouseMove += OnOverlayMouseMove;
        MouseLeave += (_, _) => _cursorRing.Visibility = Visibility.Collapsed;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseRightButtonDown += OnMouseRightButtonDown;
        KeyDown += OnKeyDown;
    }

    private static TextBlock CreateHintText(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = HintSecondary,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock CreateSeparatorDot() => new()
    {
        Text = "·",
        FontSize = 13,
        Foreground = HintSecondary,
        Margin = new Thickness(8, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Border CreateKeycap(string key) => new()
    {
        Background = KeycapBg,
        BorderBrush = KeycapBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(6, 1, 6, 1),
        Margin = new Thickness(2, 0, 2, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = key,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = HintForeground,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        Canvas.SetLeft(_cursorRing, pos.X - 11);
        Canvas.SetTop(_cursorRing, pos.Y - 11);
        _cursorRing.Visibility = Visibility.Visible;
    }

    private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 右键单击：直接结束选点并关闭
        if (_hasHandled) return;
        _hasHandled = true;
        e.Handled = true;
        Close();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_hasHandled) return;

        var isCtrlHeld = (Keyboard.Modifiers & ModifierKeys.Control) != 0
                         || (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

        var posInWindow = e.GetPosition(this);
        // WPF 的 PointToScreen 返回**物理像素**（与 Avalonia 的 PixelPoint 同义）。
        var screenPoint = PointToScreen(posInWindow);

        _waypointCounter++;
        AddVisualWaypoint(posInWindow, _waypointCounter);
        _visualPoints.Add(posInWindow);

        _onWaypoint?.Invoke(screenPoint, isCtrlHeld);

        if (!isCtrlHeld)
        {
            // 单次点击（或松开 Ctrl 的最后一点）：关闭选点遮罩
            _hasHandled = true;
            e.Handled = true;
            Close();
        }
        else
        {
            // 连续模式（按住 Ctrl）：保持遮罩，更新顶部提示
            _hintTextBlock.Text = $"已添加 {_waypointCounter} 个航点";
        }

        e.Handled = true;
    }

    private void AddVisualWaypoint(Point pt, int number)
    {
        // 如果有上一个航点，绘制虚线连线
        if (_visualPoints.Count > 0)
        {
            var prev = _visualPoints[^1];
            var line = new Line
            {
                X1 = prev.X,
                Y1 = prev.Y,
                X2 = pt.X,
                Y2 = pt.Y,
                Stroke = LineStroke,
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 5, 4 },
                StrokeDashCap = PenLineCap.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            _canvas.Children.Add(line);
        }

        // 航点圆形徽章
        var badge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = BadgeBackground,
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1.8),
            Effect = new DropShadowEffect
            {
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 0.5,
                Color = Color.FromRgb(0x38, 0xBD, 0xF8),
            },
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = number.ToString(),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = HintForeground,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        Canvas.SetLeft(badge, pt.X - 12);
        Canvas.SetTop(badge, pt.Y - 12);
        _canvas.Children.Add(badge);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Enter or Key.Space)
        {
            if (!_hasHandled)
            {
                _hasHandled = true;
                e.Handled = true;
                Close();
            }
        }
    }
}
