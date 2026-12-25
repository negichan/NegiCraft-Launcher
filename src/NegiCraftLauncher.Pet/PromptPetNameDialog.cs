using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using NegiCraftLauncher.Icons;

namespace NegiCraftLauncher.Pet;

/// <summary>
/// 修改桌宠名字的弹窗。<c>ShowAsync</c> 契约与 Avalonia 版保持一致：
/// 返回 <c>null</c> = 取消，返回空串 = 恢复继承首页名字，返回非空串 = 设为专属名字。
/// </summary>
public class PromptPetNameDialog : Window
{
    private static readonly Brush ShellBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF5, 0x10, 0x16, 0x18)));
    private static readonly Brush ShellBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush HeaderBg = Freeze(new SolidColorBrush(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush DividerBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush IconTileBg = Freeze(new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush IconTileBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush TextPrimary = Freeze(new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush TextSecondary = Freeze(new SolidColorBrush(Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ControlBg = Freeze(new SolidColorBrush(Color.FromArgb(0x94, 0x0E, 0x12, 0x14)));
    private static readonly Brush ControlHoverBg = Freeze(new SolidColorBrush(Color.FromArgb(0xA3, 0x1E, 0x22, 0x24)));
    private static readonly Brush ControlBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ControlBorderHover = Freeze(new SolidColorBrush(Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush PrimaryBg = Freeze(new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA)));
    private static readonly Brush PrimaryFg = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B)));
    private static readonly Brush CloseHoverBg = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)));

    private readonly TextBox _inputBox;
    private readonly TaskCompletionSource<string?> _tcs = new();

    private static T Freeze<T>(T f) where T : Freezable
    {
        if (f.CanFreeze) f.Freeze();
        return f;
    }

    public PromptPetNameDialog(string currentName)
    {
        Title = "修改桌宠名字";
        Width = 408; // 360 内容 + 两侧 24px 透明阴影留白
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        FocusVisualStyle = null;

        var outerGrid = new Grid { Margin = new Thickness(24) };

        // 兄弟层阴影：无黑角、不压暗半透明玻璃内部
        outerGrid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(0xA8, 0x00, 0x00, 0x00)),
            Margin = new Thickness(4, 10, 4, -2),
            IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = 22 },
        });

        var shell = new Border
        {
            Background = ShellBg,
            BorderBrush = ShellBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
        };

        var shellStack = new StackPanel();

        // 头部（可拖拽）
        var header = new Border
        {
            Background = HeaderBg,
            BorderBrush = DividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(17, 17, 0, 0),
            Padding = new Thickness(18, 12, 12, 12),
        };
        header.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconTile = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = IconTileBg,
            BorderBrush = IconTileBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new MaterialIcon
            {
                Kind = MaterialIconKind.RenameBox,
                Width = 15,
                Height = 15,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(iconTile, 0);
        headerGrid.Children.Add(iconTile);

        var titleBlock = new TextBlock
        {
            Text = "修改桌宠名字",
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleBlock, 1);
        headerGrid.Children.Add(titleBlock);

        var closeBtn = CreateCloseButton();
        closeBtn.Click += (_, _) => Cancel();
        Grid.SetColumn(closeBtn, 2);
        headerGrid.Children.Add(closeBtn);

        header.Child = headerGrid;
        shellStack.Children.Add(header);

        // 主体内容区
        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 18) };

        body.Children.Add(new TextBlock
        {
            Text = "留空确定即可恢复继承默认名字",
            FontSize = 12,
            Foreground = TextSecondary,
            Margin = new Thickness(0, 0, 0, 10),
        });

        _inputBox = new TextBox
        {
            Text = currentName,
            Height = 36,
            MinHeight = 36,
            FontSize = 13,
            Background = ControlBg,
            Foreground = TextPrimary,
            BorderBrush = ControlBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 0, 11, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null,
            Margin = new Thickness(0, 0, 0, 16),
        };
        Theme.Negi.SetPlaceholder(_inputBox, "输入新名字，留空恢复继承");
        Theme.Negi.SetCornerRadius(_inputBox, new CornerRadius(9));
        _inputBox.MouseEnter += (_, _) =>
        {
            if (!_inputBox.IsKeyboardFocusWithin) _inputBox.BorderBrush = ControlBorderHover;
        };
        _inputBox.MouseLeave += (_, _) =>
        {
            if (!_inputBox.IsKeyboardFocusWithin) _inputBox.BorderBrush = ControlBorder;
        };
        _inputBox.GotKeyboardFocus += (_, _) => _inputBox.BorderBrush = ControlBorderHover;
        _inputBox.LostKeyboardFocus += (_, _) => _inputBox.BorderBrush = ControlBorder;
        _inputBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Confirm();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Cancel();
                e.Handled = true;
            }
        };
        body.Children.Add(_inputBox);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var cancelBtn = CreateRoundedButton("取消", isPrimary: false);
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        cancelBtn.Click += (_, _) => Cancel();

        var confirmBtn = CreateRoundedButton("确定", isPrimary: true);
        confirmBtn.Click += (_, _) => Confirm();

        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(confirmBtn);
        body.Children.Add(btnPanel);

        shellStack.Children.Add(body);
        shell.Child = shellStack;
        outerGrid.Children.Add(shell);
        // 用零 Margin 根 Grid 包裹，避免 RenderTargetBitmap.Render(Content) 因 Margin 偏移裁切右/下阴影与边框
        var rootContainer = new Grid { Background = Brushes.Transparent };
        rootContainer.Children.Add(outerGrid);
        Content = rootContainer;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
        };

        Loaded += (_, _) =>
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                _inputBox.Focus();
                _inputBox.SelectAll();
            });
        };

        Closed += (_, _) =>
        {
            if (!_tcs.Task.IsCompleted)
            {
                _tcs.TrySetResult(null);
            }
        };
    }

    private static Button CreateCloseButton()
    {
        var btn = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = TextSecondary,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            FocusVisualStyle = null,
            ToolTip = "关闭 (Esc)",
            Content = new Path
            {
                Data = Geometry.Parse("M 0,0 L 9,9 M 9,0 L 0,9"),
                Width = 9,
                Height = 9,
                Stroke = TextSecondary,
                StrokeThickness = 1.35,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "Bd";
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        contentFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        contentFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(contentFactory);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, CloseHoverBg, "Bd"));
        template.Triggers.Add(hover);
        btn.Template = template;
        btn.MouseEnter += (_, _) => { if (btn.Content is Path p) p.Stroke = Brushes.White; };
        btn.MouseLeave += (_, _) => { if (btn.Content is Path p) p.Stroke = TextSecondary; };
        return btn;
    }

    private static Button CreateRoundedButton(string text, bool isPrimary)
    {
        var btn = new Button
        {
            Content = text,
            Height = 32,
            Padding = new Thickness(isPrimary ? 18 : 14, 0, isPrimary ? 18 : 14, 0),
            FontSize = 12.5,
            FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium,
            Background = isPrimary ? PrimaryBg : ControlBg,
            Foreground = isPrimary ? PrimaryFg : TextPrimary,
            BorderBrush = isPrimary ? Brushes.Transparent : ControlBorder,
            BorderThickness = isPrimary ? new Thickness(0) : new Thickness(1),
            Cursor = Cursors.Hand,
            FocusVisualStyle = null,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "Bd";
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
        borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

        var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        contentFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        contentFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(contentFactory);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        if (isPrimary)
        {
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.90, "Bd"));
        }
        else
        {
            hover.Setters.Add(new Setter(Border.BackgroundProperty, ControlHoverBg, "Bd"));
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, ControlBorderHover, "Bd"));
        }
        template.Triggers.Add(hover);
        btn.Template = template;
        return btn;
    }

    private void Confirm()
    {
        _tcs.TrySetResult(_inputBox.Text ?? "");
        Close();
    }

    private void Cancel()
    {
        _tcs.TrySetResult(null);
        Close();
    }

    /// <summary>
    /// 与 Avalonia 版同名同签名。非模态显示，返回的 Task 在用户确定/取消/关窗时完成。
    /// </summary>
    public static Task<string?> ShowAsync(Window? owner, string currentName)
    {
        var dlg = new PromptPetNameDialog(currentName);

        // 桌宠窗口带 WS_EX_NOACTIVATE：给它当 Owner 会让本窗也继承"不被激活"的行为，
        // 所以只在宿主是普通可激活窗口时才挂 Owner。
        if (owner is { IsVisible: true } && (owner.ShowActivated || owner.IsActive))
        {
            dlg.Owner = owner;
        }

        dlg.Show();
        return dlg._tcs.Task;
    }
}
