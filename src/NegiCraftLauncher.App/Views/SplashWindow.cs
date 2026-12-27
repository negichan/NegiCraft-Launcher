using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NegiCraftLauncher.App.Controls;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Views;

/// <summary>
/// Lightweight borderless splash window running on its own dedicated STA UI thread so the
/// hopping fox logo appears in ~20ms and stays smooth at 60 FPS even while the main UI thread
/// initializes the view model and parses the main window XAML.
/// </summary>
internal sealed class SplashHandle
{
    private readonly ManualResetEventSlim _ready = new(false);
    private Dispatcher? _dispatcher;
    private Window? _window;
    private FrameworkElement? _card;
    private int _dismissed;

    public static SplashHandle ShowOnDedicatedThread()
    {
        var handle = new SplashHandle();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            handle._dispatcher = dispatcher;
            var (window, card) = CreateSplashWindow();
            handle._window = window;
            handle._card = card;

            window.Loaded += (_, _) =>
            {
                if (MotionEngine.Enabled)
                {
                    var scale = new ScaleTransform(0.90, 0.90);
                    var move = new TranslateTransform(0, 10);
                    var group = new TransformGroup();
                    group.Children.Add(scale);
                    group.Children.Add(move);
                    card.RenderTransformOrigin = new Point(0.5, 0.5);
                    card.RenderTransform = group;

                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var dur = TimeSpan.FromMilliseconds(280);
                    card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, 1, dur) { EasingFunction = ease });
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, 1, dur) { EasingFunction = ease });
                    move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, dur) { EasingFunction = ease });
                }
                else
                {
                    card.Opacity = 1;
                }
                handle._ready.Set();
            };

            window.Show();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "NCL-Splash",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        // Wait briefly so the splash is physically on screen before heavy main-thread startup begins.
        handle._ready.Wait(TimeSpan.FromMilliseconds(400));
        return handle;
    }

    public Task DismissAsync()
    {
        if (Interlocked.Exchange(ref _dismissed, 1) != 0)
            return Task.CompletedTask;

        var dispatcher = _dispatcher;
        var window = _window;
        var card = _card;
        if (dispatcher is null || window is null || card is null)
            return Task.CompletedTask;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (!MotionEngine.Enabled || !window.IsVisible)
                {
                    window.Close();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    tcs.TrySetResult(true);
                    return;
                }

                var scale = new ScaleTransform(1, 1);
                var move = new TranslateTransform(0, 0);
                var group = new TransformGroup();
                group.Children.Add(scale);
                group.Children.Add(move);
                card.RenderTransformOrigin = new Point(0.5, 0.5);
                card.RenderTransform = group;

                var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
                var dur = TimeSpan.FromMilliseconds(120);
                var fade = new DoubleAnimation(card.Opacity, 0, dur) { EasingFunction = ease };
                fade.Completed += (_, _) =>
                {
                    try { window.Close(); } catch { }
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    tcs.TrySetResult(true);
                };

                card.BeginAnimation(UIElement.OpacityProperty, fade);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.94, dur) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.94, dur) { EasingFunction = ease });
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -10, dur) { EasingFunction = ease });
            }
            catch
            {
                try { window.Close(); } catch { }
                try { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); } catch { }
                tcs.TrySetResult(true);
            }
        });
        return tcs.Task;
    }

    private static (Window Window, FrameworkElement Card) CreateSplashWindow()
    {
        var loader = new LogoLoader
        {
            LogoSize = 96,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
        };

        var window = new Window
        {
            Title = "NegiCraft Launcher",
            Width = 140,
            Height = 140,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = loader,
            UseLayoutRounding = true,
        };

        return (window, loader);
    }
}
