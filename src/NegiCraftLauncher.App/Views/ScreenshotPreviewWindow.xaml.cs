using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class ScreenshotPreviewWindow : Window
{
    private MainWindowViewModel? _vm;
    private bool _hasFittedInitialSize;
    private bool _isConfirmingDelete;

    public ScreenshotPreviewWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => FitInitialSizeToImage();
        Closed += OnClosed;
    }

    private void OnDragStripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1 && !_isConfirmingDelete)
            DragMove();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isConfirmingDelete)
        {
            if (e.Key == Key.Escape)
            {
                HideDeleteConfirm();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        if (_vm is null || _vm.EditingScreenshots.Count <= 1 || _vm.SelectedScreenshotPreview is null)
            return;

        if (e.Key is Key.Left or Key.Right)
        {
            var list = _vm.EditingScreenshots;
            var idx = list.IndexOf(_vm.SelectedScreenshotPreview);
            if (idx < 0) return;
            var next = e.Key == Key.Right
                ? (idx + 1) % list.Count
                : (idx - 1 + list.Count) % list.Count;
            _vm.SelectedScreenshotPreview = list[next];
            e.Handled = true;
        }
    }

    private void OnDeleteButtonClick(object sender, RoutedEventArgs e)
    {
        var item = _vm?.SelectedScreenshotPreview;
        if (item is null) return;
        DeleteConfirmMessage.Text = string.Format(Loc.Current.Get("dialog.deleteScreenshotMsg"), item.FileName);
        _isConfirmingDelete = true;
        DeleteConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void OnDeleteConfirmBackdropClick(object sender, MouseButtonEventArgs e) => HideDeleteConfirm();

    private void OnCancelDeleteClick(object sender, RoutedEventArgs e) => HideDeleteConfirm();

    private void OnConfirmDeleteClick(object sender, RoutedEventArgs e)
    {
        var vm = _vm;
        var item = vm?.SelectedScreenshotPreview;
        HideDeleteConfirm();
        if (vm is null || item is null) return;

        // 先释放当前 Image 引用，确保没有任何托管引用再占着该文件。
        PreviewImage.Source = null;
        vm.DeleteScreenshotWithoutPrompt(item);
        if (vm.SelectedScreenshotPreview is not null)
            LoadPreviewImage();
    }

    private void HideDeleteConfirm()
    {
        _isConfirmingDelete = false;
        DeleteConfirmOverlay.Visibility = Visibility.Collapsed;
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
            UpdateTitleAndImage();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedScreenshotPreview))
            UpdateTitleAndImage();
    }

    private void UpdateTitleAndImage()
    {
        if (_isConfirmingDelete)
            HideDeleteConfirm();
        var name = _vm?.SelectedScreenshotPreview?.FileName;
        Title = string.IsNullOrWhiteSpace(name) ? "NegiCraft Launcher" : name;
        LoadPreviewImage();
    }

    private int _previewLoadVersion;

    private async void LoadPreviewImage()
    {
        var path = _vm?.SelectedScreenshotPreview?.FilePath;
        var version = ++_previewLoadVersion;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            PreviewImage.Source = null;
            return;
        }

        try
        {
            // 后台一次性读入内存并立即关闭文件句柄，避免 WPF 锁文件及阻塞 UI 线程。
            var bitmap = await Task.Run(() =>
            {
                var bytes = File.ReadAllBytes(path);
                using var ms = new MemoryStream(bytes);
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = ms;
                img.EndInit();
                img.Freeze();
                return img;
            });
            if (version == _previewLoadVersion) PreviewImage.Source = bitmap;
        }
        catch
        {
            if (version == _previewLoadVersion) PreviewImage.Source = null;
        }
    }

    private void FitInitialSizeToImage()
    {
        if (_hasFittedInitialSize) return;
        _hasFittedInitialSize = true;

        if (PreviewImage.Source is not BitmapSource src || src.PixelWidth <= 0 || src.PixelHeight <= 0)
            return;

        var workArea = SystemParameters.WorkArea;
        var maxW = Math.Max(MinWidth, workArea.Width * 0.78);
        var maxH = Math.Max(MinHeight, workArea.Height * 0.78);

        var scale = Math.Min(1.0, Math.Min(maxW / src.PixelWidth, maxH / src.PixelHeight));
        var w = Math.Max(MinWidth, src.PixelWidth * scale);
        var h = Math.Max(MinHeight, src.PixelHeight * scale);

        Width = w;
        Height = h;
        Left = workArea.Left + (workArea.Width - w) / 2;
        Top = workArea.Top + (workArea.Height - h) / 2;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        PreviewImage.Source = null;
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }
    }
}
