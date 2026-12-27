using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lanhang.Core.Services;
using Lanhang.Desktop.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 独立网页窗口：办事大厅 / 赣青二课各自开一个，而不是塞进主窗口导航。
///
/// 这两个站点都是按手机端设计的（办事大厅需要伪装官方客户端 UA，
/// 赣青二课是 uni-app 的移动端单页应用），所以窗口按手机分辨率打开
/// （420×860，接近主流手机的逻辑分辨率），而不是铺成桌面宽度的窗口。
///
/// 办事大厅沿用 Android 端实测的协议：现取 ldapToken 走一遍网关（落地地址 + Cookie），
/// 且对**每个**发往 nchu.edu.cn 的请求（含子资源）注入 Token / Version / DeviceID 伪装头，
/// 否则网关会回 403「请使用南昌航空大学客户端」。
/// </summary>
public sealed partial class WebAppWindow : Window
{
    private const string GqhwUrl = "https://gqhw.jxmediacenter.com/#/";

    /// <summary>手机逻辑视口宽度（网页按这个 CSS 宽度布局）</summary>
    private const int BaseViewportWidth = 420;

    /// <summary>默认放大倍数：窗口 420×860 在桌面上偏小，等比放大到 1.25 倍</summary>
    private const double DefaultScale = 1.25;

    private const int SwRestore = 9;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpShowWindow = 0x0040;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private readonly Session _session;
    private readonly CookieJar _cookies;
    private readonly WorkbenchPreflight _preflight;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly DispatcherQueue _dispatcherQueue;

    /// <summary>
    /// 按站点隔离的 WebView2 环境（办事大厅与第三方赣青二课分开 UserDataFolder）。
    /// </summary>
    private static readonly ConcurrentDictionary<string, CoreWebView2Environment> SharedEnvironments = new();
    private static readonly ConcurrentDictionary<string, Task<CoreWebView2Environment>> EnvironmentTasks = new();

    private readonly SemaphoreSlim _openLock = new(1, 1);
    private string? _token;
    private string? _currentUrl;
    private bool _coreConfigured;
    private bool _closed;

    public WebAppWindow(Session session, CookieJar cookies, WorkbenchPreflight preflight)
    {
        InitializeComponent();

        _session = session;
        _cookies = cookies;
        _preflight = preflight;

        Closed += (_, _) =>
        {
            _closed = true;
            try
            {
                Browser.Close();
            }
            catch
            {
            }
        };

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        // 图标与应用一致（默认会是空白 exe 图标）
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            _appWindow.SetIcon(iconPath);
        }

        ApplyPhoneSize();

        // 拖动窗口改变大小：网页按「当前宽度 / 手机基准宽度」整体缩放，保持手机布局比例
        BrowserHost.SizeChanged += (_, e) => UpdateZoom(e.NewSize.Width);
    }

    public Task OpenWorkbenchAsync() => OpenAsync("办事大厅", workbench: true);

    public Task OpenGqhwAsync() => OpenAsync("赣青二课", workbench: false);

    private async Task OpenAsync(string title, bool workbench)
    {
        Title = title;
        _appWindow.Title = title;
        ErrorBar.Title = title;
        ErrorBar.IsOpen = false;
        LoadingText.Text = $"正在打开{title}…";
        LoadingOverlay.Visibility = Visibility.Visible;

        BringToFront();
        // 入口在主导航的 SelectionChanged 里触发，调用链返回后 NavigationView 还会处理点击/恢复选中项，
        // 那一步会把主窗口重新激活并把本窗口压回去。所以等这次输入事件处理完（低优先级队列）再提一次。
        _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, BringToFront);

        try
        {
            // 重复点入口会再次进来：同一窗口的打开流程串行化，避免两次打开抢同一个控件
            await _openLock.WaitAsync();
            try
            {
                if (_closed) return;

                if (!HasWebView2Runtime())
                {
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    ShowError("未检测到 WebView2 运行时，请点击工具栏右上角按钮在系统浏览器中打开。");
                    return;
                }

                var profile = workbench ? "workbench" : "gqhw";
                var environment = await GetSharedEnvironmentAsync(profile);
                await Browser.EnsureCoreWebView2Async(environment);
                await ConfigureCoreAsync(workbench);

                string target;
                if (workbench)
                {
                    var launch = await _preflight.PrepareAsync();
                    _token = launch.Token;
                    InjectSessionCookie();
                    target = launch.Url;
                }
                else
                {
                    // 赣青二课是校外独立站点，不走学校网关，直接用桌面浏览器身份
                    target = GqhwUrl;
                }

                if (_closed) return;

                _currentUrl = target;
                // 不用 Browser.Source：它是隐式初始化入口，会在控件未就绪时另建默认环境；
                // 显式 Ensure 之后统一走 CoreWebView2.Navigate
                Browser.CoreWebView2.Navigate(target);
            }
            finally
            {
                _openLock.Release();
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            ShowError($"内嵌浏览器初始化失败：{ex.Message}。请检查系统是否安装了 WebView2 运行时（Win11 自带）。");
        }
    }

    /// <summary>
    /// 显示本窗口并提到前台。
    ///
    /// WinUI 3 的 <see cref="Window.Activate"/> 内部只调 ShowWindow / SetActiveWindow，
    /// **不会调 SetForegroundWindow**（microsoft-ui-xaml#7595）。主窗口正处前台时，
    /// 新开的窗口就只会在 z-order 里垫到主窗口下面。
    /// 这里两步都做：SetWindowPos(HWND_TOP) 保证 z-order 压过主窗口（不受前台锁影响），
    /// SetForegroundWindow 再请求键盘焦点；调用发生在用户点击入口的同一调用链里，
    /// 进程持有前台权限，系统通常会接受。
    /// </summary>
    private void BringToFront()
    {
        if (_closed) return;
        if (IsIconic(_hwnd)) ShowWindow(_hwnd, SwRestore);
        Activate();
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetForegroundWindow(_hwnd);
    }

    private static bool HasWebView2Runtime()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch
        {
            return false;
        }
    }

    /// <summary>按站点名取共享 WebView2 环境（办事大厅与第三方站点隔离目录，失败不缓存以便重试）</summary>
    private static Task<CoreWebView2Environment> GetSharedEnvironmentAsync(string profile)
    {
        if (SharedEnvironments.TryGetValue(profile, out var ready))
        {
            return Task.FromResult(ready);
        }

        return EnvironmentTasks.GetOrAdd(profile, CreateSharedEnvironmentAsync);
    }

    private static async Task<CoreWebView2Environment> CreateSharedEnvironmentAsync(string profile)
    {
        try
        {
            // WebView2 的运行时数据目录默认在 exe 旁边，装到 Program Files 后不可写会直接初始化失败；
            // 统一放到 %LOCALAPPDATA%\LanhangLite\WebView2\<profile>，安装到任意目录都可用且互不共享 Cookie
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LanhangLite",
                "WebView2",
                profile);
            Directory.CreateDirectory(userData);

            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, null);
            SharedEnvironments[profile] = environment;
            return environment;
        }
        catch
        {
            EnvironmentTasks.TryRemove(profile, out _);
            throw;
        }
    }

    private async Task ConfigureCoreAsync(bool workbench)
    {
        if (_coreConfigured) return;
        _coreConfigured = true;

        var core = Browser.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;

        if (workbench)
        {
            core.Settings.UserAgent = LanhangHttp.UserAgent;
            await ApplyClientHintsAsync(core);

            // 子请求注入：网关对 CSS/JS/接口请求同样校验 Token 头
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) =>
            {
                if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri)) return;
                if (!WorkbenchPreflight.IsAllowedSchoolUri(uri)) return;

                var headers = args.Request.Headers;
                headers.SetHeader("User-Agent", LanhangHttp.UserAgent);
                headers.SetHeader("Version", Session.AppVersion);
                headers.SetHeader("DeviceID", _session.DeviceId);
                if (!string.IsNullOrEmpty(_token))
                {
                    headers.SetHeader("Token", _token);
                }
            };
        }

        core.HistoryChanged += (_, _) => BackButton.IsEnabled = core.CanGoBack;
        core.NavigationStarting += (_, args) =>
        {
            if (workbench && !WorkbenchPreflight.IsAllowedSchoolUri(args.Uri))
            {
                args.Cancel = true;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                ShowError("办事大厅尝试跳转到非学校 HTTPS 域名，已阻止该跳转。");
                return;
            }

            _currentUrl = args.Uri;
            LoadingOverlay.Visibility = Visibility.Visible;
        };
        core.NavigationCompleted += (_, args) =>
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            BackButton.IsEnabled = core.CanGoBack;

            if (!args.IsSuccess)
            {
                ShowError($"页面加载失败（{args.WebErrorStatus}）。可以点刷新或关闭本窗口后重试。");
            }
        };

        // CoreWebView2 就绪后补一次缩放：窗口构造时的 SizeChanged 早于 controller 创建，会被忽略
        UpdateZoom(BrowserHost.ActualWidth);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Browser.CoreWebView2?.CanGoBack == true)
        {
            Browser.CoreWebView2.GoBack();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) =>
        Browser.CoreWebView2?.Reload();

    private async void OnOpenExternalClick(object sender, RoutedEventArgs e)
    {
        var url = Browser.CoreWebView2?.Source;
        if (string.IsNullOrWhiteSpace(url)) url = _currentUrl;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    /// <summary>会话注入：CookieJar 里 RCESESSIONID 的 path 是 /api，复制一份 path=/ 才发得到 /workbench</summary>
    private void InjectSessionCookie()
    {
        var session = _cookies.FirstSessionCookieValue(LanhangHttp.BaseUrl);
        if (string.IsNullOrEmpty(session)) return;

        var core = Browser.CoreWebView2;
        var cookie = core.CookieManager.CreateCookie(
            "RCESESSIONID", session, "nginx-1.app.nchu.edu.cn", "/");
        cookie.IsHttpOnly = true;
        core.CookieManager.AddOrUpdateCookie(cookie);
    }

    /// <summary>
    /// 让 Client Hints 与伪造 UA 一致。
    /// 只设 UserAgent 的话，sec-ch-ua 仍会声明真实浏览器（Edge/Chrome），
    /// 服务端做一致性校验时一眼就能看出不是官方客户端。
    /// </summary>
    private static async Task ApplyClientHintsAsync(CoreWebView2 core)
    {
        try
        {
            var metadata = new
            {
                brands = new[] { new { brand = "Chromium", version = "153" } },
                fullVersionList = new[] { new { brand = "Chromium", version = "153.0.8010.36" } },
                fullVersion = "153.0.8010.36",
                platform = "Android",
                platformVersion = "16.0.0",
                architecture = "",
                model = "23116PN5BC",
                mobile = true,
            };

            var payload = JsonSerializer.Serialize(new
            {
                userAgent = LanhangHttp.UserAgent,
                acceptLanguage = "zh-CN,zh;q=0.9",
                platform = "Android",
                userAgentMetadata = metadata,
            });

            await core.CallDevToolsProtocolMethodAsync("Network.setUserAgentOverride", payload);
        }
        catch
        {
            // DevTools 协议不可用时忽略：Settings.UserAgent 已生效，先保证能打开
        }
    }

    /// <summary>
    /// 按手机分辨率等比放大设定窗口尺寸（默认 1.25 倍），超出屏幕时收缩到工作区的 92%。
    /// </summary>
    private void ApplyPhoneSize()
    {
        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;

        var width = Math.Min((int)(BaseViewportWidth * DefaultScale), work.Width - 80);
        var height = Math.Min((int)(860 * DefaultScale), (int)(work.Height * 0.92));

        _appWindow.Resize(new SizeInt32(width, height));
        CenterWindow(width, height);
    }

    /// <summary>
    /// 窗口宽度变化时按「当前宽度 / 手机基准宽度」等比缩放整个网页：
    /// 拖大窗口内容整体变大、拖小整体变小，始终保持手机布局（不重排成桌面宽度）。
    /// </summary>
    private void UpdateZoom(double width)
    {
        if (width <= 0) return;

        var zoom = Math.Clamp(width / BaseViewportWidth, 0.7, 2.5);
        BrowserScale.ScaleX = zoom;
        BrowserScale.ScaleY = zoom;
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void CenterWindow(int width, int height)
    {
        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        _appWindow.Move(new PointInt32(
            work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2));
    }
}
