using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Repositories;
using Lanhang.Core.Services;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 桌面悬浮课表：280×160、无边框、置顶、不进任务栏 / Alt+Tab（ui-spec §6）。
///
/// 交互：
/// - **按住拖动**移动窗口（自己实现，不占用系统 Caption —— 否则双击会被系统当成最大化）；
/// - **双击**在「紧凑卡片」与「今天/明天的完整课程列表」之间切换；
/// - 右键：打开主窗口 / 隐藏悬浮窗。
/// </summary>
public sealed partial class FloatingScheduleWindow : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int WindowWidth = 280;
    private const int CompactHeight = 160;
    private const int ExpandedHeight = 540;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private readonly Session _session;
    private readonly ScheduleWeek _week;
    private readonly ScheduleRepository _repository;
    private readonly DispatcherQueueTimer _timer;
    private readonly AppWindow _appWindow;

    private ScheduleData? _data;
    private long _lastPositionSavedAt;

    /// <summary>已经尝试预取过的周次（跨周显示明天时避免反复请求）</summary>
    private int? _prefetchedWeek;

    // 拖动状态
    private bool _dragging;
    private bool _moved;
    private ScreenPoint _dragStartCursor;
    private PointInt32 _dragStartWindow;

    // 展开状态
    private bool _expanded;

    public FloatingScheduleWindow(Session session, ScheduleWeek week, ScheduleRepository repository)
    {
        InitializeComponent();

        _session = session;
        _week = week;
        _repository = repository;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd));

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        _appWindow.IsShownInSwitchers = false;

        if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }

        // Win11 圆角 8px；Win10 上这个属性不存在，调用失败直接忽略
        var round = DwmwcpRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));

        _appWindow.Resize(new SizeInt32(WindowWidth, CompactHeight));
        RestorePosition();

        BuildContextMenu();

        // 位置记忆（节流 500ms：拖动时 Changed 高频触发，不能每次都写盘）
        _appWindow.Changed += (_, args) =>
        {
            if (!args.DidPositionChange) return;
            var now = Environment.TickCount64;
            if (now - _lastPositionSavedAt < 500) return;
            _lastPositionSavedAt = now;

            var position = _appWindow.Position;
            _session.FloatingLeft = position.X;
            _session.FloatingTop = position.Y;
        };

        // 倒计时精确到分钟，30 秒刷新一次足够
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(30);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        Refresh();
    }

    /// <summary>课表数据更新（主窗口推送；没推送过就读缓存）</summary>
    public void UpdateSchedule(ScheduleData data)
    {
        _data = data;
        Refresh();
        if (_expanded) RebuildExpandedList();
    }

    public void ShowFloating()
    {
        _appWindow.Show();
        Refresh();
    }

    public void HideFloating() => _appWindow.Hide();

    private void RestorePosition()
    {
        var left = _session.FloatingLeft;
        var top = _session.FloatingTop;

        if (left >= 0 && top >= 0)
        {
            _appWindow.Move(new PointInt32(left, top));
            return;
        }

        // 默认位置：工作区右侧居中（不挡主要内容区）
        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        _appWindow.Move(new PointInt32(
            work.X + work.Width - WindowWidth - 24,
            work.Y + (work.Height - CompactHeight) / 2));
    }

    // ---------------------------------------------------------------- 拖动

    /// <summary>
    /// 点关闭按钮时标记 Handled，阻止事件冒泡到 RootGrid：
    /// 否则 RootGrid 会 CapturePointer 并进入拖动判定，按钮收不到释放、点不动。
    /// </summary>
    private void OnCloseButtonPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    /// <summary>关闭悬浮课表：把设置里的开关一起关掉（下次进设置页显示为关）</summary>
    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        _session.FloatingSchedule = false;
        HideFloating();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        RootGrid.CapturePointer(e.Pointer);

        _dragging = true;
        _moved = false;
        GetCursorPos(out _dragStartCursor);
        _dragStartWindow = _appWindow.Position;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        if (!GetCursorPos(out var cursor)) return;

        var dx = cursor.X - _dragStartCursor.X;
        var dy = cursor.Y - _dragStartCursor.Y;

        // 3px 阈值：双击/单击不移动窗口，只有按住拖动才移动
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 3) return;

        _moved = true;
        _appWindow.Move(new PointInt32(_dragStartWindow.X + dx, _dragStartWindow.Y + dy));
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        RootGrid.ReleasePointerCaptures();
    }

    // ---------------------------------------------------------------- 展开 / 收起

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _expanded = !_expanded;
        ApplyExpandedState();
    }

    /// <summary>展开：窗口加高，显示今天（无课时明天）的全部课程；收起恢复紧凑卡片</summary>
    private void ApplyExpandedState()
    {
        var pos = _appWindow.Position;

        if (_expanded)
        {
            CompactPanel.Visibility = Visibility.Collapsed;
            CourseProgress.Visibility = Visibility.Collapsed;
            CourseList.Visibility = Visibility.Visible;
            DoubleTapHint.Text = "· 双击收起";
            RebuildExpandedList();

            // 展开后底边不能超出工作区
            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var y = pos.Y;
            if (y + ExpandedHeight > work.Y + work.Height)
            {
                y = Math.Max(work.Y, work.Y + work.Height - ExpandedHeight);
            }

            _appWindow.MoveAndResize(new RectInt32(pos.X, y, WindowWidth, ExpandedHeight));
            return;
        }

        CourseList.Visibility = Visibility.Collapsed;
        CompactPanel.Visibility = Visibility.Visible;
        CourseProgress.Visibility = Visibility.Visible;
        DoubleTapHint.Text = "· 双击展开";
        _appWindow.MoveAndResize(new RectInt32(pos.X, pos.Y, WindowWidth, CompactHeight));
        Refresh();
    }

    /// <summary>展开列表：今天有课显示今天，否则显示明天（跨周读缓存 / 后台拉取）</summary>
    private void RebuildExpandedList()
    {
        CourseList.Items.Clear();

        var data = _data ?? _repository.TryLoadCached(null);
        if (data?.WeekInfo is not { } info)
        {
            StageText.Text = "悬浮课表";
            CourseList.Items.Add(ListMessage("还没有课表数据，打开一次课表后会显示"));
            return;
        }

        var now = DateTime.Now;
        var todayWeek = _week.RawWeekOf(now, info.CurrentWeekNumber, info.StartWeekNumber, info.EndWeekNumber);
        var todayIndex = ((int)now.DayOfWeek + 6) % 7;
        var today = todayWeek is { } currentWeek ? DayCourses.Of(data, todayIndex, currentWeek) : [];

        if (today.Count > 0)
        {
            StageText.Text = "今天";
            FillList(today);
            return;
        }

        // 今天无课 → 明天的全部课程
        var tomorrow = now.AddDays(1);
        var week = _week.RawWeekOf(tomorrow, info.CurrentWeekNumber, info.StartWeekNumber, info.EndWeekNumber);
        if (week is null)
        {
            StageText.Text = "今天";
            CourseList.Items.Add(ListMessage("今天没有课"));
            return;
        }

        var dayIndex = ((int)tomorrow.DayOfWeek + 6) % 7;
        var source = data;

        if (week.Value != todayWeek)
        {
            var cached = _repository.TryLoadCached(week.Value);
            if (cached is not null)
            {
                source = cached;
            }
            else if (_prefetchedWeek != week.Value)
            {
                _prefetchedWeek = week.Value;
                _ = PrefetchWeekAsync(week.Value);
            }
        }

        var blocks = DayCourses.Of(source, dayIndex, week.Value);
        StageText.Text = "明天";

        if (blocks.Count == 0)
        {
            CourseList.Items.Add(ListMessage(week.Value == todayWeek
                ? "明天没有课"
                : "课表还没有下一周的数据，稍后会自动刷新"));
            return;
        }

        FillList(blocks);
    }

    private void FillList(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            CourseList.Items.Add(BuildRow(block));
        }
    }

    private static TextBlock ListMessage(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["HintTextStyle"],
        Margin = new Thickness(0, 16, 0, 0),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>一行课程：开始时间 + 课程名 + 时段与教室</summary>
    private static Grid BuildRow(Block block)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 7, 0, 7) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var time = new TextBlock
        {
            Text = PeriodClock.StartText(block.Start) ?? "",
            Style = (Style)Application.Current.Resources["TimeLabelStyle"],
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 0, 0),
        };
        Grid.SetColumn(time, 0);
        row.Children.Add(time);

        var body = new StackPanel { Spacing = 2 };
        body.Children.Add(new TextBlock
        {
            Text = block.Name,
            Style = (Style)Application.Current.Resources["CellTitleStyle"],
        });

        var detail = PeriodClock.RangeText(block.Start, block.End);
        if (!string.IsNullOrWhiteSpace(block.Room))
        {
            detail = string.IsNullOrEmpty(detail) ? block.Room : $"{detail} · {block.Room}";
        }

        body.Children.Add(new TextBlock
        {
            Text = detail,
            Style = (Style)Application.Current.Resources["CellSubtitleStyle"],
        });

        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    // ---------------------------------------------------------------- 右键菜单

    private void BuildContextMenu()
    {
        var menu = new MenuFlyout();

        var open = new MenuFlyoutItem { Text = "打开主窗口" };
        open.Click += (_, _) => App.MainWindowRef?.BringToFront();
        menu.Items.Add(open);

        var hide = new MenuFlyoutItem { Text = "隐藏悬浮窗" };
        hide.Click += (_, _) =>
        {
            _session.FloatingSchedule = false;
            HideFloating();
        };
        menu.Items.Add(hide);

        RootGrid.ContextFlyout = menu;
    }

    // ---------------------------------------------------------------- 紧凑视图刷新

    private void Refresh()
    {
        var data = _data ?? _repository.TryLoadCached(null);
        if (data?.WeekInfo is not { } info)
        {
            StageText.Text = "悬浮课表";
            TitleText.Text = "还没有课表数据";
            DetailText.Text = "打开一次课表后会显示在这里";
            CourseProgress.Value = 0;
            return;
        }

        var now = DateTime.Now;
        var week = _week.RawWeekOf(now, info.CurrentWeekNumber, info.StartWeekNumber, info.EndWeekNumber);
        if (week is null)
        {
            StageText.Text = "假期中";
            TitleText.Text = "不在学期内";
            DetailText.Text = "";
            CourseProgress.Value = 0;
            return;
        }

        var dayIndex = ((int)now.DayOfWeek + 6) % 7;
        var blocks = DayCourses.Of(data, dayIndex, week.Value);
        var minutes = now.Hour * 60 + now.Minute;

        var current = blocks.FirstOrDefault(b =>
            PeriodClock.StartMinute(b.Start) <= minutes && minutes < PeriodClock.EndMinute(b.End));

        if (current is not null)
        {
            var startMinute = PeriodClock.StartMinute(current.Start);
            var endMinute = PeriodClock.EndMinute(current.End);
            var span = Math.Max(1, endMinute - startMinute);
            var remain = Math.Max(0, endMinute - minutes);

            // 状态行顺带给出当天课程节数（对齐 Linux 端）
            StageText.Text = $"正在上课 · 共 {blocks.Count} 节";
            TitleText.Text = WithRoom(current);
            DetailText.Text = $"{PeriodClock.StartText(current.Start)}-{PeriodClock.EndText(current.End)} · 还剩 {remain} 分钟";
            CourseProgress.Value = Math.Clamp((minutes - startMinute) / (double)span, 0, 1);
            return;
        }

        // 今天无课 → 自动展示明天的第一节（用户不用再翻课表）
        if (blocks.Count == 0)
        {
            ShowTomorrow(data, now, info, week.Value);
            return;
        }

        var next = blocks
            .Where(b => PeriodClock.StartMinute(b.Start) > minutes)
            .OrderBy(b => b.Start)
            .FirstOrDefault();

        if (next is not null)
        {
            var diff = PeriodClock.StartMinute(next.Start) - minutes;
            var when = diff < 60 ? $"{diff} 分钟后" : PeriodClock.StartText(next.Start) ?? "";

            StageText.Text = $"下一节 · 共 {blocks.Count} 节";
            TitleText.Text = WithRoom(next);
            DetailText.Text = $"{PeriodClock.RangeText(next.Start, next.End)} · {when}";
            CourseProgress.Value = 0;
            return;
        }

        StageText.Text = $"今天 · 共 {blocks.Count} 节课";
        TitleText.Text = "今天的课结束了";
        DetailText.Text = $"今天共 {blocks.Count} 节课";
        CourseProgress.Value = 0;
    }

    /// <summary>今天无课时显示明天的安排（跨周/学期边界用 RawWeekOf 判断）</summary>
    private void ShowTomorrow(ScheduleData data, DateTime now, WeekInfo info, int todayWeek)
    {
        var tomorrow = now.AddDays(1);
        var week = _week.RawWeekOf(tomorrow, info.CurrentWeekNumber, info.StartWeekNumber, info.EndWeekNumber);

        if (week is null)
        {
            // 明天已不在学期内（学期最后一天 / 假期）
            StageText.Text = "今天";
            TitleText.Text = "今天没有课";
            DetailText.Text = "";
            CourseProgress.Value = 0;
            return;
        }

        var dayIndex = ((int)tomorrow.DayOfWeek + 6) % 7;
        var blocks = DayCourses.Of(data, dayIndex, week.Value);

        // 明天属于另一周（周日看周一）：当前周的数据里没有它的课，
        // 先读该周的缓存；没有缓存就后台拉一次（每个周只尝试一次，避免 30 秒轮询反复请求）
        if (blocks.Count == 0 && week.Value != todayWeek)
        {
            var otherWeek = _repository.TryLoadCached(week.Value);
            if (otherWeek is not null)
            {
                blocks = DayCourses.Of(otherWeek, dayIndex, week.Value);
            }
            else if (_prefetchedWeek != week.Value)
            {
                _prefetchedWeek = week.Value;
                _ = PrefetchWeekAsync(week.Value);
            }
        }

        StageText.Text = blocks.Count > 0
            ? $"明天 · 共 {blocks.Count} 节 · 今天没课"
            : week.Value == todayWeek
                ? "今天没有课 · 明天也没有课"
                : "明天 · 数据加载中";
        CourseProgress.Value = 0;

        if (blocks.Count == 0)
        {
            TitleText.Text = "明天没有课";
            DetailText.Text = week.Value == todayWeek ? "" : "课表还没有下一周的数据，稍后会自动刷新";
            return;
        }

        var first = blocks[0];
        TitleText.Text = WithRoom(first);
        DetailText.Text = $"{PeriodClock.RangeText(first.Start, first.End)} · 明天 {PeriodClock.StartText(first.Start)}";
    }

    /// <summary>跨周时后台拉一次下一周课表（成功后重绘；失败静默，等用户打开课表或下个周期）</summary>
    private async Task PrefetchWeekAsync(int week)
    {
        try
        {
            await _repository.FetchAsync(week);
            Refresh();
            if (_expanded) RebuildExpandedList();
        }
        catch
        {
            // 网络问题：保持「稍后会自动刷新」的提示，不打扰用户
        }
    }

    private static string WithRoom(Block block) =>
        string.IsNullOrWhiteSpace(block.Room) ? block.Name : $"{block.Name} · {block.Room}";
}
