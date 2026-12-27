using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Lanhang.Core.Services;
using Lanhang.Desktop.Services;
using Lanhang.Desktop.Views;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Lanhang.Desktop;

/// <summary>
/// 应用外壳：标题栏、导航、托盘、窗口生命周期。
///
/// 这里刻意只放「窗口/导航」这类纯 Shell 职责 —— 业务逻辑在 ViewModel 与 Services 里，
/// 这个文件不应随着功能增加而变长。
/// </summary>
public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private const string KeyWinX = "window.x";
    private const string KeyWinY = "window.y";
    private const string KeyWinW = "window.w";
    private const string KeyWinH = "window.h";
    private const string KeyWinMax = "window.maximized";

    private readonly Session _session;
    private readonly AppStore _store;
    private readonly ThemeService _theme;
    private readonly NavigationService _navigation;
    private readonly NotificationService _notifications;
    private readonly WebAppWindowService _webApps;

    private readonly AppWindow _appWindow;
    private TrayIcon? _tray;
    private bool _exiting;

    /// <summary>上一次真实占用的导航项（办事大厅/二课开独立窗口后要把选中态还给它）</summary>
    private object? _lastNavItem;
    private bool _restoringNav;

    public MainWindow(
        Session session,
        AppStore store,
        ThemeService theme,
        NavigationService navigation,
        NotificationService notifications,
        WebAppWindowService webApps)
    {
        InitializeComponent();

        _session = session;
        _store = store;
        _theme = theme;
        _navigation = navigation;
        _notifications = notifications;
        _webApps = webApps;

        Title = "蓝航 Lite";

        if (Content is FrameworkElement shellRoot)
        {
            shellRoot.Loaded += (_, _) => PerformanceProbe.Mark("shell.root.loaded");
        }

        // 标题栏与内容一体：系统按钮仍由 Windows 绘制，这是 Win11 现代应用的通行做法。
        // `--classic-titlebar` 是排查开关：怀疑「点不进去」与扩展标题栏有关时用它对照。
        var classicTitleBar = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--classic-titlebar", StringComparison.OrdinalIgnoreCase));

        if (classicTitleBar)
        {
            ExtendsContentIntoTitleBar = false;
            RootGrid.RowDefinitions[0].Height = new GridLength(0);
            AppTitleBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            // 🔴 构造时布局还没跑，AppTitleBar 的实际尺寸是 0；
            // SetTitleBar 在尺寸为 0 时会把整窗当作拖动区（控件收不到点击）。
            // 布局完成后再设一次，让它拿到真实的 48px 高。
            if (Content is FrameworkElement root)
            {
                root.Loaded += (_, _) =>
                {
                    SetTitleBar(AppTitleBar);
                    // 激活一次：某些情况下窗口显示但不拿焦点，第一次点击只用来激活，
                    // 用户会以为「点不进去」。
                    Activate();
                };
            }
        }

        ApplyBackdrop();
        _theme.Attach(this);
        _theme.Apply();

        _appWindow = ConfigureWindow();
        _appWindow.Closing += OnAppWindowClosing;

        _navigation.Attach(ContentFrame);
        _notifications.TryRegister();
        _tray = new TrayIcon("蓝航 Lite", ActivateFromTray, ExitApp);

        if (_session.IsLoggedIn)
        {
            Nav.IsPaneVisible = true;
            Nav.IsEnabled = true;
            Nav.SelectedItem = Nav.MenuItems[0];
        }
        else
        {
            // 未登录时**隐藏**导航而不是禁用：
            // 禁用的 NavigationView 会把内部 Frame 的内容一块拦掉 hit-test，
            // 表现为「登录页的输入框 / 按钮点不动」（2026-12-07 用户反馈）。
            // 登录页需要全宽，所以导航条直接收起，容器保持可用、内容可点。
            Nav.IsPaneVisible = false;
            _navigation.NavigateTo<LoginPage>();
        }
    }

    /// <summary>Mica 优先，Win10 回退 Acrylic，再不行纯色</summary>
    private void ApplyBackdrop()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
    }

    private AppWindow ConfigureWindow()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(880 * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(560 * scale);
        }

        // 1180×760 DIP：按当前窗口 DPI 换算成物理像素，避免高缩放屏下窗口缩成一半
        var defaultWidth = (int)Math.Round(1180 * scale);
        var defaultHeight = (int)Math.Round(760 * scale);
        var savedWidth = _store.GetInt(KeyWinW);
        var savedHeight = _store.GetInt(KeyWinH);

        var width = savedWidth >= (int)Math.Round(880 * scale) ? savedWidth : defaultWidth;
        var height = savedHeight >= (int)Math.Round(560 * scale) ? savedHeight : defaultHeight;
        appWindow.Resize(new SizeInt32(width, height));

        if (_store.Contains(KeyWinX) && _store.Contains(KeyWinY))
        {
            var x = _store.GetInt(KeyWinX);
            var y = _store.GetInt(KeyWinY);
            if (IsPositionVisible(x, y, width, height))
            {
                appWindow.Move(new PointInt32(x, y));
            }
        }

        if (_store.GetBool(KeyWinMax) && appWindow.Presenter is OverlappedPresenter maxPresenter)
        {
            maxPresenter.Maximize();
        }

        // exe 已内嵌图标；这里再显式设一次，保证未打包模式下任务栏/Alt+Tab 也正确
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        return appWindow;
    }

    private static bool IsPositionVisible(int x, int y, int width, int height)
    {
        try
        {
            var areas = DisplayArea.FindAll();
            for (var i = 0; i < areas.Count; i++)
            {
                var work = areas[i].WorkArea;
                var overlapX = Math.Min(x + width, work.X + work.Width) - Math.Max(x, work.X);
                var overlapY = Math.Min(y + height, work.Y + work.Height) - Math.Max(y, work.Y);
                if (overlapX >= 120 && overlapY >= 80) return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private void SaveWindowBounds()
    {
        try
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                if (presenter.State == OverlappedPresenterState.Minimized) return;
                var maximized = presenter.State == OverlappedPresenterState.Maximized;
                _store.Set(KeyWinMax, maximized);
                if (maximized) return;
            }

            var pos = _appWindow.Position;
            var size = _appWindow.Size;
            _store.SetMany(new[]
            {
                new System.Collections.Generic.KeyValuePair<string, string>(KeyWinX, pos.X.ToString()),
                new System.Collections.Generic.KeyValuePair<string, string>(KeyWinY, pos.Y.ToString()),
                new System.Collections.Generic.KeyValuePair<string, string>(KeyWinW, size.Width.ToString()),
                new System.Collections.Generic.KeyValuePair<string, string>(KeyWinH, size.Height.ToString()),
            });
        }
        catch
        {
        }
    }

    /// <summary>登录成功后由 LoginPage 调用</summary>
    public void AfterLogin()
    {
        Nav.IsPaneVisible = true;
        Nav.IsEnabled = true;
        Nav.SelectedItem = Nav.MenuItems[0];
        _navigation.NavigateTo<SchedulePage>();
    }

    /// <summary>退出登录后回到登录页</summary>
    public void AfterLogout()
    {
        _webApps.CloseAll();
        // 同上：切回登录页时导航条要收起，但不能置 Enabled=false（否则登录页控件全部失活）
        Nav.IsPaneVisible = false;
        Nav.SelectedItem = null;
        _navigation.NavigateTo<LoginPage>();
    }

    /// <summary>开机自启（--tray）时直接进托盘，不弹窗前打扰</summary>
    public void HideToTray() => _appWindow.Hide();

    private void ActivateFromTray()
    {
        _appWindow.Show();
        Activate();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveWindowBounds();
        if (_exiting) return;

        // 收进托盘的前提是托盘真的建起来了；否则会变成「关不掉」
        if (_tray?.IsAvailable == true && _session.CloseToTray)
        {
            args.Cancel = true;
            sender.Hide();

            // 窗口一消失，用户会以为程序退了 —— 第一次给一条通知说明它还在后台。
            if (!_session.TrayHintShown)
            {
                _notifications.Show("蓝航 Lite 仍在后台运行",
                    "点击托盘图标可重新打开窗口。要彻底退出，请右键托盘图标选择「退出」。");
                _session.TrayHintShown = true;
            }
        }
    }

    /// <summary>再次双击程序时把已有窗口提到前台（单实例）</summary>
    public void BringToFront()
    {
        _appWindow.Show();
        Activate();
    }

    public void ExitApp()
    {
        SaveWindowBounds();
        _exiting = true;
        _webApps.CloseAll();
        _tray?.Dispose();
        Application.Current.Exit();
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_restoringNav) return;

        if (!_session.IsLoggedIn)
        {
            _navigation.NavigateTo<LoginPage>();
            return;
        }

        if (args.IsSettingsSelected)
        {
            _lastNavItem = Nav.SettingsItem;
            _navigation.NavigateTo<SettingsPage>();
            return;
        }

        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string;

        // 办事大厅 / 赣青二课：开独立窗口，不占用主窗口导航 —— 选中态恢复给原页面
        if (tag is "workbench" or "gqhw")
        {
            _ = tag == "workbench" ? _webApps.ShowWorkbenchAsync() : _webApps.ShowGqhwAsync();

            _restoringNav = true;
            Nav.SelectedItem = _lastNavItem ?? Nav.MenuItems[0];
            _restoringNav = false;
            return;
        }

        _lastNavItem = args.SelectedItem;

        switch (tag)
        {
            case "grades":
                _navigation.NavigateTo<GradesPage>();
                break;
            case "campusnet":
                _navigation.NavigateTo<CampusNetPage>();
                break;
            case "moments":
                _navigation.NavigateTo<MomentsPage>();
                break;
            default:
                _navigation.NavigateTo<SchedulePage>();
                break;
        }
    }

    // ---------------------------------------------------------------- 快捷键

    private void OnScheduleShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SelectNav(0);
    }

    private void OnGradesShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SelectNav(1);
    }

    private void OnCampusNetShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SelectNav(2);
    }

    private void OnMomentsShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SelectNav(3);
    }

    private void OnWorkbenchShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SelectNav(4);
    }

    private void OnGqhwShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SelectNav(5);
    }

    /// <summary>
    /// Ctrl+, 打开设置。
    /// VirtualKey 枚举里没有逗号键（VK_OEM_COMMA = 0xBC），KeyboardAccelerator 声明不出来，
    /// 只能在 KeyDown 里判裸键码 + Control 状态。
    /// </summary>
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        const int VkOemComma = 0xBC;
        if ((int)e.Key != VkOemComma) return;

        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
        if ((ctrl & Windows.UI.Core.CoreVirtualKeyStates.Down) == 0) return;

        if (!_session.IsLoggedIn) return;
        Nav.SelectedItem = Nav.SettingsItem;
        e.Handled = true;
    }

    /// <summary>index = 0..3 对应课表/成绩/校园网/工作圈</summary>
    private void SelectNav(int index)
    {
        if (!_session.IsLoggedIn) return;
        if (index >= 0 && index < Nav.MenuItems.Count)
        {
            Nav.SelectedItem = Nav.MenuItems[index];
        }
    }
}
