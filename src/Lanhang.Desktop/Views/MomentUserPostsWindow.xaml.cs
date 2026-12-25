using System.Collections.Generic;
using System.Linq;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Lanhang.Desktop.Views;

/// <summary>个人动态独立窗口，关闭后仍返回个人资料弹窗。</summary>
public sealed partial class MomentUserPostsWindow : Window
{
    private static readonly List<MomentUserPostsWindow> OpenWindows = new();
    private string _userId;
    private readonly AppWindow _appWindow;

    public static MomentUserPostsWindow OpenFor(MomentUserPostsViewModel viewModel, string userId, string displayName)
    {
        var existing = OpenWindows.FirstOrDefault(window => ReferenceEquals(window.ViewModel, viewModel));
        if (existing is not null)
        {
            if (existing._userId != userId)
            {
                existing._userId = userId;
                existing._appWindow.Title = $"{displayName} · 个人动态";
                _ = existing.ViewModel.LoadAsync(userId, displayName);
            }
            existing.Activate();
            return existing;
        }

        var window = new MomentUserPostsWindow(viewModel, userId, displayName);
        window.Activate();
        return window;
    }

    public MomentUserPostsWindow(MomentUserPostsViewModel viewModel, string userId, string displayName)
    {
        ViewModel = viewModel;
        _userId = userId;
        InitializeComponent();
        RootGrid.DataContext = ViewModel;
        if (App.MainWindowRef?.Content is FrameworkElement mainContent)
        {
            RootGrid.RequestedTheme = mainContent.RequestedTheme;
        }

        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Title = $"{displayName} · 个人动态";
        _appWindow.Resize(new SizeInt32(1040, 760));

        OpenWindows.Add(this);
        Closed += (_, _) =>
        {
            ViewModel.CancelPendingOperations();
            OpenWindows.Remove(this);
        };
        RootGrid.Loaded += OnLoaded;
    }

    public MomentUserPostsViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnLoaded;
        await ViewModel.LoadAsync(_userId, ViewModel.DisplayName);
    }

    private void OnImageTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
            new ImageViewerWindow(new List<string> { url }, 0).Activate();
        }
    }

    private void OnErrorBarClosed(Microsoft.UI.Xaml.Controls.InfoBar sender, object args) =>
        ViewModel.ErrorMessage = null;
}
