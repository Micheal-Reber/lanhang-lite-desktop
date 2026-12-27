using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Lanhang.Desktop.Helpers;
using Lanhang.Desktop.Services;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 课表页。code-behind 只做 View 职责：
/// 1. 把 ViewModel 产出的数据画成网格（创建控件）；
/// 2. 键盘快捷键转成 ViewModel 命令；
/// 3. 导出文件选择器、新建课程对话框（控件交互）。
///
/// 周次推算、缓存、自建课程存储、导出内容全在 ViewModel / core 里。
/// </summary>
public sealed partial class SchedulePage : Page
{
    private bool _loaded;
    private double _lastWidth = -1;
    private double _lastHeight = -1;
    private readonly DispatcherQueueTimer? _resizeTimer;

    public SchedulePage(ScheduleViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        // 拖动窗口时会连续触发 SizeChanged；合并成停顿后的最后一次重绘，
        // 避免每个中间尺寸都销毁并重建整张课表控件树。
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        if (dispatcher is not null)
        {
            _resizeTimer = dispatcher.CreateTimer();
            _resizeTimer.Interval = TimeSpan.FromMilliseconds(80);
            _resizeTimer.Tick += (_, _) => RedrawGrid(force: false);
        }

        ViewModel.GridInvalidated += (_, _) => RedrawGrid(force: true);

        // 窗口尺寸变化时重算列宽/行高：网格跟随窗口缩放，而不是固定尺寸让用户拖滚动条
        GridScroller.SizeChanged += (_, _) =>
        {
            if (_resizeTimer is null)
            {
                RedrawGrid(force: false);
                return;
            }

            _resizeTimer.Stop();
            _resizeTimer.Start();
        };

        Unloaded += (_, _) => _resizeTimer?.Stop();
        Unloaded += (_, _) => ViewModel.CancelPendingOperations();

        Loaded += OnLoaded;
    }

    public ScheduleViewModel ViewModel { get; }

    /// <summary>按 ScrollViewer 的当前视口重画网格（减去 GridHost 的左右/下边距）</summary>
    private void RedrawGrid(bool force)
    {
        _resizeTimer?.Stop();

        var width = Math.Max(0, GridScroller.ActualWidth - 24);
        var height = Math.Max(0, GridScroller.ActualHeight - 12);

        // 拖动窗口会连续触发 SizeChanged，尺寸没实质变化就不重建控件树
        if (!force && Math.Abs(width - _lastWidth) < 2 && Math.Abs(height - _lastHeight) < 2)
        {
            return;
        }

        _lastWidth = width;
        _lastHeight = height;
        var renderStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ScheduleGridRenderer.Render(GridHost, ViewModel.Days, width, height, OnCourseCardClick);
        PerformanceProbe.RecordElapsed("schedule.grid.render", renderStartedAt);
    }

    private async void OnCourseCardClick(Block block, int dayIndex)
    {
        try
        {
            var lines = new List<string>
            {
                $"时间：{DayCourses.DayName(dayIndex)} 第 {block.Start}-{block.End} 节（{PeriodClock.RangeText(block.Start, block.End)}）",
            };
            if (!string.IsNullOrWhiteSpace(block.Room)) lines.Add($"教室：{block.Room}");
            if (!string.IsNullOrWhiteSpace(block.Teacher)) lines.Add($"教师：{block.Teacher}");

            await ShowMessageAsync(block.Name, string.Join("\n", lines));
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"打开课程详情失败：{ex.Message}";
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        await ViewModel.InitializeAsync();
    }

    // ---------------------------------------------------------------- 快捷键

    private void OnRefreshShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Execute(ViewModel.RefreshCommand);
    }

    private bool IsTextInputFocused()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        return focused is TextBox or PasswordBox or ComboBox or AutoSuggestBox;
    }

    private void OnPreviousWeekShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsTextInputFocused()) return;
        args.Handled = true;
        Execute(ViewModel.PreviousWeekCommand);
    }

    private void OnNextWeekShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsTextInputFocused()) return;
        args.Handled = true;
        Execute(ViewModel.NextWeekCommand);
    }

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    // ---------------------------------------------------------------- 导出

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var context = ViewModel.BuildExportContext();
        if (context is null)
        {
            await ShowMessageAsync("还没有课表数据", "先等课表加载完成（本周课程显示出来）再导出。");
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"蓝航课表_{DateTime.Now:yyyyMMdd}",
        };
        picker.FileTypeChoices.Add("日历文件（.ics）", new List<string> { ".ics" });
        picker.FileTypeChoices.Add("表格（.csv）", new List<string> { ".csv" });

        // 未打包 WinUI 应用：Picker 必须绑定窗口句柄，否则直接抛异常
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowRef!));

        try
        {
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var isCsv = file.FileType.Equals(".csv", StringComparison.OrdinalIgnoreCase);
            var text = isCsv ? ScheduleExporter.BuildCsv(context) : ScheduleExporter.BuildIcs(context);

            // CSV 带 BOM：Excel 打开中文才不会乱码；ICS 不带（部分日历软件会把 BOM 当内容）
            File.WriteAllText(file.Path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: isCsv));

            await ShowMessageAsync("导出完成", $"{Path.GetFileName(file.Path)} 已保存。");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("导出失败", ex.Message);
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    // ---------------------------------------------------------------- 新建课程

    private async void OnNewCourseClick(object sender, RoutedEventArgs e)
    {
        FillCourseCombos();
        RefreshLocalCourseList();
        CourseErrorBar.IsOpen = false;
        NewCourseDialog.XamlRoot = XamlRoot;
        await NewCourseDialog.ShowAsync();
    }

    /// <summary>下拉项只填充一次；周次上限跟随学期末周</summary>
    private void FillCourseCombos()
    {
        if (CourseDayCombo.Items.Count > 0) return;

        for (var day = 0; day < 7; day++)
        {
            CourseDayCombo.Items.Add(new ComboBoxItem { Content = DayCourses.DayName(day) });
        }

        for (var period = 1; period <= PeriodClock.Count; period++)
        {
            CourseStartCombo.Items.Add(new ComboBoxItem { Content = period.ToString() });
            CourseEndCombo.Items.Add(new ComboBoxItem { Content = period.ToString() });
        }

        var maxWeek = Math.Max(20, Math.Min(ViewModel.EndWeek, 30));
        for (var week = 1; week <= maxWeek; week++)
        {
            CourseWeekStartCombo.Items.Add(new ComboBoxItem { Content = week.ToString() });
            CourseWeekEndCombo.Items.Add(new ComboBoxItem { Content = week.ToString() });
        }

        CourseDayCombo.SelectedIndex = 0;
        CourseOddEvenCombo.SelectedIndex = 0;
        CourseStartCombo.SelectedIndex = 0;
        CourseEndCombo.SelectedIndex = 1;
        CourseWeekStartCombo.SelectedIndex = 0;
        CourseWeekEndCombo.SelectedIndex = Math.Clamp(ViewModel.EndWeek - 1, 0, maxWeek - 1);
    }

    private void OnSaveLocalCourse(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var name = CourseNameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            args.Cancel = true;
            CourseErrorBar.Message = "课程名不能为空。";
            CourseErrorBar.IsOpen = true;
            return;
        }

        var start = CourseStartCombo.SelectedIndex + 1;
        var end = Math.Max(start, CourseEndCombo.SelectedIndex + 1);
        var weekStart = CourseWeekStartCombo.SelectedIndex + 1;
        var weekEnd = Math.Max(weekStart, CourseWeekEndCombo.SelectedIndex + 1);

        if (weekEnd > 30)
        {
            args.Cancel = true;
            CourseErrorBar.Message = "周次超出范围。";
            CourseErrorBar.IsOpen = true;
            return;
        }

        ViewModel.AddLocalCourse(new LocalCourse
        {
            Name = name,
            Teacher = CourseTeacherBox.Text.Trim(),
            Room = CourseRoomBox.Text.Trim(),
            DayIndex = Math.Max(0, CourseDayCombo.SelectedIndex),
            Start = start,
            End = end,
            WeekStart = weekStart,
            WeekEnd = weekEnd,
            OddEven = CourseOddEvenCombo.SelectedIndex switch { 1 => "odd", 2 => "even", _ => "" },
        });

        CourseNameBox.Text = "";
        CourseTeacherBox.Text = "";
        CourseRoomBox.Text = "";
        CourseErrorBar.IsOpen = false;
        // 保存后关闭对话框：继续添加就再点一次「新建课程」
    }

    private void RefreshLocalCourseList()
    {
        LocalCourseList.Items.Clear();
        var items = ViewModel.LocalCourses;

        if (items.Count == 0)
        {
            LocalCourseList.Items.Add(new TextBlock
            {
                Text = "还没有自建课程",
                Style = (Style)Application.Current.Resources["HintTextStyle"],
            });
            return;
        }

        foreach (var course in items)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var periods = course.Start == course.End ? $"{course.Start}" : $"{course.Start}-{course.End}";
            var oddEven = course.OddEven switch { "odd" => "单周", "even" => "双周", _ => "" };
            var text = new TextBlock
            {
                Text = $"{course.Name} · {DayCourses.DayName(course.DayIndex)} 第 {periods} 节 · " +
                       $"{course.WeekStart}-{course.WeekEnd} 周{oddEven}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(text, 0);
            row.Children.Add(text);

            var delete = new Button { Content = "删除", Tag = course.Id };
            delete.Click += (_, _) =>
            {
                ViewModel.RemoveLocalCourse(course.Id);
                RefreshLocalCourseList();
            };
            Grid.SetColumn(delete, 1);
            row.Children.Add(delete);

            LocalCourseList.Items.Add(row);
        }
    }

    private void OnErrorBarClosed(InfoBar sender, object args) =>
        ViewModel.ErrorMessage = null;
}
