using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 工作圈配图的大图查看：黑底、按原图比例定窗口，可左右翻页。
///
/// 同一动态的多张图放在一起，翻到边界时给出提示；Esc 关闭，← → 翻页。
/// </summary>
public sealed partial class ImageViewerWindow : Window
{
    /// <summary>打开中的查看器。WinUI 3 的 Window 需要保持引用，否则可能被 GC 回收导致窗口消失。</summary>
    private static readonly List<ImageViewerWindow> Open = new();

    private readonly IReadOnlyList<string> _urls;
    private readonly AppWindow _appWindow;
    private int _index;
    private bool _sized;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _hintTimer;

    public ImageViewerWindow(IReadOnlyList<string> urls, int index)
    {
        InitializeComponent();

        _urls = urls;
        _index = Math.Clamp(index, 0, Math.Max(0, urls.Count - 1));

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd));

        Open.Add(this);
        Closed += (_, _) => Open.Remove(this);

        // 只有一张图时不显示翻页控件
        var visibility = urls.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PrevButton.Visibility = visibility;
        NextButton.Visibility = visibility;
        CounterPanel.Visibility = visibility;

        // 先给一个默认尺寸；图片加载完成后按实际比例调整（见 FitToImage）
        _appWindow.Resize(new SizeInt32(760, 560));
        CenterOnScreen(760, 560);

        // 键盘翻页：焦点放在根容器上；点过按钮后事件仍会冒泡到这里
        RootGrid.Loaded += (_, _) => RootGrid.Focus(FocusState.Programmatic);

        LoadCurrent();
    }

    private void LoadCurrent()
    {
        if (_urls.Count == 0) return;

        var bitmap = new BitmapImage();

        bitmap.ImageOpened += (sender, _) =>
        {
            // 只在首次按图片比例定窗口：翻页时尺寸不来回跳
            if (_sized || sender is not BitmapImage { PixelWidth: > 0, PixelHeight: > 0 } ready) return;

            _sized = true;
            FitToImage(ready.PixelWidth, ready.PixelHeight);
        };
        bitmap.ImageFailed += (_, _) => ShowHint("图片加载失败");

        try
        {
            bitmap.UriSource = new Uri(_urls[_index]);
        }
        catch
        {
            ShowHint("图片地址无效");
            return;
        }

        PreviewImage.Source = bitmap;
        Counter.Text = $"{_index + 1} / {_urls.Count}";
        Title = _urls.Count > 1 ? $"查看图片（{_index + 1} / {_urls.Count}）" : "查看图片";
    }

    private void Go(int delta)
    {
        var next = _index + delta;

        if (next < 0)
        {
            ShowHint("已经到第一页");
            return;
        }

        if (next >= _urls.Count)
        {
            ShowHint("已经到最后一页");
            return;
        }

        _index = next;
        LoadCurrent();
    }

    private void ShowHint(string text)
    {
        HintText.Text = text;
        HintPanel.Visibility = Visibility.Visible;

        _hintTimer?.Stop();
        _hintTimer = DispatcherQueue.CreateTimer();
        _hintTimer.Interval = TimeSpan.FromSeconds(1.6);
        _hintTimer.IsRepeating = false;
        _hintTimer.Tick += (_, _) =>
        {
            HintPanel.Visibility = Visibility.Collapsed;
            _hintTimer?.Stop();
        };
        _hintTimer.Start();
    }

    /// <summary>窗口按图片比例取尺寸，避免竖图被拉成一个大横窗</summary>
    private void FitToImage(int pixelWidth, int pixelHeight)
    {
        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;

        var scale = Math.Min(1.0, Math.Min(
            area.Width * 0.9 / pixelWidth,
            area.Height * 0.9 / pixelHeight));

        var width = (int)Math.Max(360, pixelWidth * scale + 28);
        var height = (int)Math.Max(300, pixelHeight * scale + 28);

        _appWindow.Resize(new SizeInt32(width, height));
        CenterOnScreen(width, height);
    }

    private void CenterOnScreen(int width, int height)
    {
        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        _appWindow.Move(new PointInt32(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2));
    }

    private void OnPrevClick(object sender, RoutedEventArgs e) => Go(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Go(1);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                e.Handled = true;
                break;
            case VirtualKey.Left:
            case VirtualKey.PageUp:
                Go(-1);
                e.Handled = true;
                break;
            case VirtualKey.Right:
            case VirtualKey.PageDown:
                Go(1);
                e.Handled = true;
                break;
        }
    }
}
