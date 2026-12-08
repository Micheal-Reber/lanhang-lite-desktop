# AGENTS.md — 蓝航 Lite · Windows 桌面端

南昌航空大学「蓝航」的第三方 Windows 客户端。WinUI 3（C# / .NET 8）原生实现，
MVVM + 依赖注入。**本仓库只含桌面端**，不含 Android 工程。

- 界面视觉与交互判据：`docs/windows-ui-spec.md`
- 技术与工程规范：`docs/windows-dev-conventions.md`（下面只摘要在本仓库高频用到的部分）
- 选型与历史取舍：`docs/windows-port-research.md`

---

## 1. 技术栈（不得擅自更换）

C# / .NET 8 / WinUI 3 / Windows App SDK 1.8 / XAML / MVVM /
CommunityToolkit.Mvvm / Microsoft.Extensions.DependencyInjection。

禁止：Electron、React/Vue、HTML 界面、WebView 冒充整个应用、自绘控件模仿原生控件。
**例外**：显示第三方 H5 页面时用 WebView 是正当用途（目前没做，计划走系统浏览器）。

SQLite 暂不引入：课表是「按周 JSON 文件」，登录态是键值 JSON。

---

## 2. 分层与边界

```
src/Lanhang.Core/       协议与规则，零 UI 依赖，可被单测与自测程序复用
  Models/               与服务端一一对应（中文键用 JsonPropertyName 钉死）
  Repositories/         课表仓储（按周缓存）、成绩仓储
  Services/             网络、Cookie、RSA、JWT、会话、存储、认证业务
  Domain/               纯规则：PeriodClock / ScheduleWeek / DayCourses
src/Lanhang.Desktop/    WinUI 3 应用（Views / ViewModels / Services / Helpers / Converters / Resources / Assets）
src/Lanhang.Tests/      xunit 单元测试（纯逻辑）
src/Lanhang.SelfTest/   联网冒烟测试（真实网络，不进 CI）
```

MVVM 边界：

| 允许 | 不允许 |
|---|---|
| View 创建控件、设 Grid 坐标、处理 PasswordBox 明文 | View 里发请求、算周次、拼错误文案 |
| View 把控件事件转成 ViewModel 的命令/属性赋值 | ViewModel 引用 `Button`/`Grid` 等控件类型 |
| ViewModel 通过事件通知 View「该重画了」 | ViewModel 直接操作 `GridHost.Children` |
| Service 里做业务（认证、提醒调度） | 业务逻辑塞进 `MainWindow.xaml.cs` |

判断标准：**删掉 XAML 后，这个类还能不能编译**。ViewModel 必须能。
课表网格是唯一例外：必须创建控件，放在 `Helpers/ScheduleGridRenderer`，输入是
`IReadOnlyList<IReadOnlyList<Block>>`（Domain 的产物），不带业务判断。

---

## 3. 依赖注入

- 组合根只有一个：`App.ConfigureServices`。
- core 的注册写在 `Lanhang.Core/LanhangServiceCollectionExtensions.AddLanhangCore(root)`，
  桌面端、自测、单测共用。
- 页面通过**构造函数**拿 ViewModel；`NavigationService` 用「从容器取实例 → 赋给 Frame.Content」，
  因为 `Frame.Navigate(typeof(Page))` 要求无参构造，与注入冲突。
- ViewModel 是 Transient（每次进页面一个新实例），服务按 Singleton/Transient 明确区分。

容器只会解析**注册过的服务类型**，编译期查不出运行时 `InvalidOperationException`：

| 类型 | 处理 |
|---|---|
| `Func<T>` / `Action` | `AddSingleton(sp => new X(...))` |
| 基本类型（`string rootDir`、`int port`） | 包成 `StoragePaths` 这类配置对象 |
| 带默认值的可选参数 | 不能依赖默认值，容器会当作必填 |

实际踩过：`services.AddSingleton<ScheduleWeek>()` 启动即炸，因为 `Func<long>` 解析不出来。

---

## 4. 构建与质量门槛

本机 SDK 在 `E:\dev\dotnet8`（这台机器原本只装了运行时）。

```powershell
$DOTNET = "E:\dev\dotnet8\dotnet.exe"

$DOTNET build LanhangLite.Desktop.sln -c Debug     # 0 error
$DOTNET test src/Lanhang.Tests                     # 全绿
$DOTNET run --project src/Lanhang.SelfTest         # 联网三项 PASS
```

提交前必须全绿。冷启动检查（崩溃即失败）：启动后 8 秒内进程不得退出；
判断以 PowerShell 的 `Start-Process + WaitForExit` 为准（Git Bash 对 GUI 进程退出码不可靠）。

**GUI 表面测试（点击、输入、截图）由用户执行**，agent 负责构建、单测、自检、
logcat 等价物（`%LOCALAPPDATA%\LanhangLite\crash.log`）与数据校验。

发布：`bash publish.sh`（`DOTNET` 环境变量可覆盖默认 dotnet 路径）。
发布产物在 `dist/<时间戳>/`，**已 gitignore，不要提交**。

---

## 5. 启动与发布必须「看得见」

未打包 WinUI 应用在 `OnLaunched` 里抛异常时，**进程会继续跑、窗口一个都不建**，
用户看到的只有「双击没反应」。因此：

1. `OnLaunched` 全体包 try/catch；
2. 异常写 `%LOCALAPPDATA%\LanhangLite\crash.log`（`CrashLog.Write`）；
3. 同时弹原生 `MessageBox`（此时 XAML 还不一定可用），把堆栈路径写进弹窗；
4. `Application.UnhandledException` / `AppDomain.UnhandledException` /
   `TaskScheduler.UnobservedTaskException` 三条路径都要接。

排查口径：**进程在 ≠ 启动成功**。必须看 `MainWindowHandle != 0` 且标题正确。
弹窗标题必须与主窗口标题不同（用「蓝航 Lite · 启动失败」），否则自检会把错误弹窗当主窗口。

`dotnet publish` **不会**复制 `*.xbf` 与 `resources.pri`。缺了它们
`MainWindow.InitializeComponent()` 会抛 `XamlParseException`。`publish.sh` 因此在
publish 之后从 Release 的 build 输出补齐，并断言 xbf 数量 > 0，不满足直接失败。

验证发布包必须**跑一次**并满足三条：进程未退出、`MainWindowTitle == "蓝航 Lite"`、
`crash.log` 没有新增记录。

---

## 6. 异步与错误文案

- 网络一律 `async/await` + `CancellationToken` 透传；`ConfigureAwait(false)` 只用在 core 里。
- 预期内的失败（业务码、网络不通）**不抛到 UI 线程**：Service 返回可展示的文案，
  或 Repository 抛 `ApiException` 由 ViewModel 捕获转成 `ErrorMessage`。
- `async void` 只允许出现在事件处理器，且必须自带 try/catch 或调用已知安全的命令。
- 所有 `InfoBar` 的错误文案必须能说清「发生了什么 + 怎么办」，不要只显示异常类型。
- 不用假数据冒充实现；`SampleData` 已删除，所有列表走真实仓储。
- 不留没有说明的 TODO；要么做完，要么在 README / 文档登记为「未实现」并写清原因。

---

## 7. 资源与主题

- 颜色**只能**用系统 ThemeResource（`TextFillColorPrimaryBrush`、`CardBackgroundFillColorDefaultBrush` 等），
  仓库里不出现十六进制颜色（课程色板除外，那是内容色）。
- 字号只用 Caption / Body / BodyStrong / Subtitle / Title / TitleLarge；圆角只用 4 / 8。
- 样式集中在 `src/Lanhang.Desktop/Resources/Styles.xaml`，页面里不写内联 Style。
- 主题切换入口只有 `ThemeService.Apply()`，不要在别处改 `RequestedTheme`。

---

## 8. 已知偏差（有意为之，改前先讨论）

| 偏差 | 理由 |
|---|---|
| 标题栏自绘（`ExtendsContentIntoTitleBar` + 48px 条） | Win11 现代应用（设置、资源管理器、Terminal）都这么做；系统按钮仍由 Windows 绘制，Snap 布局、双击最大化、拖拽都保留。**不是**自绘按钮。 |
| 托盘图标手写 `Shell_NotifyIcon` | H.NotifyIcon 之类要跟 WinAppSDK/WinRT.Runtime 版本对齐（已被 SettingsCard 坑过一次）；user32 无版本风险。 |
| 设置行手写（不用 CommunityToolkit SettingsCard） | 8.3 依赖 WinRT.Runtime 2.2，与 WinAppSDK 1.8 的 2.1 冲突（CS1705）。 |
| `WindowsSdkPackageVersion` 手动指定 10.0.26100.56 | CommunityToolkit.Mvvm 8.4 的硬要求；SDK 8.0.404 自带的投影包版本更低。 |
| 工作圈的详情/搜索/过滤/个人主页用 **Dialog** 而非新页面 | 主导航扁平（无返回栈），Dialog 能自然回到原滚动位置。 |

---

## 9. 不能动的协议常量（否则登录/课表直接坏）

桌面端要伪装成官方客户端才能通过服务端校验。以下内容**看起来像「残留的 Android 代码」，
但它们是协议事实，不是本仓库的 Android 依赖**：

- `LanhangHttp` / `MiniappApi` / `CampusNetApi` 里的 **UA 指纹**
  （`Linux; Android 16`、`NchuApp/1.0.14`、`MicroMessenger/8.0.47.2560` 等）；
- 登录 body 的 `agent.platform = "Android"`、`device_info` 字段；
- 握手请求头 `Token` / `Version` / `DeviceID`；
- 成功码（主 API `10000`、miniapp `0`、工作圈 `20000`、auth 过期 `20003`）。

清理「Android 字样」时**只能删注释**，不能改这些值。改之前先跑 SelfTest 确认。

---

## 10. 数据与隐私

`%LOCALAPPDATA%\LanhangLite\`：

- `store.json`：登录态、设置、已弹出的提醒标记
- `cookies.json`：Cookie（明文，与本机登录会话等价，勿外传）
- `cache/schedule_*.json`：课表按周缓存

删掉整个目录等于恢复出厂。**不要在公开仓库、Issue、截图里带上该目录的内容**；
诊断日志与截图里出现真实学号/姓名/手机号时必须打码。

---

## 11. 仓库约定

- 发布产物 `dist/`、`dist-fd/`、`bin/`、`obj/`、`.vs/` 一律不提交。
- 临时调试文件（抓包、截图、一次性脚本）不要留在仓库根目录。
- 协议调研、接口清单写进 `docs/`；改功能时同步更新对应文档，避免文档与实现漂移。
