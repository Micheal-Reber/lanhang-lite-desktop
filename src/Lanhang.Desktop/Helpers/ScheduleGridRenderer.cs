using System;
using System.Collections.Generic;
using Lanhang.Core.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Block = Lanhang.Core.Domain.Block;
using Typography = Microsoft.UI.Xaml.Documents.Typography;

namespace Lanhang.Desktop.Helpers;

/// <summary>
/// 把「每天有哪些课」画成 7×12 网格。
///
/// 这是纯 View 层职责（创建 Control、设 Grid 坐标），所以放在 Helpers 而不是 ViewModel：
/// ViewModel 不该知道 Button 和 Grid 的存在，但它产出的 <see cref="Block"/> 决定这里的布局。
///
/// 关键点：每门课是一个真正的 Button —— 悬停、按下、焦点框、Tab 可达、Enter 激活、
/// 读屏朗读全部由控件模板自带（见 docs/windows-ui-spec.md §5.1）。
/// </summary>
public static class ScheduleGridRenderer
{
    public const double TimeColumnWidth = 60;
    /// <summary>列宽/行高的兜底值（布局尺寸未知时），也是拉伸时的最小/最大值</summary>
    public const double DayColumnWidth = 146;
    public const double MinDayColumnWidth = 110;
    public const double MaxDayColumnWidth = 240;
    public const double HeaderHeight = 34;
    public const double PeriodRowHeight = 46;
    public const double MinPeriodRowHeight = 40;
    public const double MaxPeriodRowHeight = 96;

    /// <summary>课程色板（浅色主题）：8 个中等明度色相</summary>
    private static readonly Color[] LightCourseColors =
    [
        Color.FromArgb(255, 0x2B, 0x7A, 0xB8),
        Color.FromArgb(255, 0x2E, 0x8B, 0x74),
        Color.FromArgb(255, 0xC2, 0x61, 0x2F),
        Color.FromArgb(255, 0x6B, 0x5A, 0xA6),
        Color.FromArgb(255, 0xB8, 0x47, 0x7E),
        Color.FromArgb(255, 0xB0, 0x80, 0x20),
        Color.FromArgb(255, 0x4F, 0x8A, 0x3A),
        Color.FromArgb(255, 0xB0, 0x4A, 0x4A),
    ];

    /// <summary>课程色板（深色主题）：提高明度与饱和度以保证深底对比度</summary>
    private static readonly Color[] DarkCourseColors =
    [
        Color.FromArgb(255, 0x60, 0xB0, 0xEC),
        Color.FromArgb(255, 0x58, 0xC4, 0xA8),
        Color.FromArgb(255, 0xE8, 0x8D, 0x5C),
        Color.FromArgb(255, 0x9C, 0x8B, 0xDC),
        Color.FromArgb(255, 0xE0, 0x78, 0xAA),
        Color.FromArgb(255, 0xDC, 0xB0, 0x4C),
        Color.FromArgb(255, 0x7C, 0xBC, 0x64),
        Color.FromArgb(255, 0xDF, 0x7A, 0x7A),
    ];

    private sealed record RenderResources(
        Style DayHeader,
        Style DayHeaderToday,
        Style PeriodNumber,
        Style TimeLabel,
        Style CourseCardButton,
        Style CellTitle,
        Style CellSubtitle,
        Brush TodayTint,
        Brush GridLine,
        Brush ConflictBrush,
        bool IsDark);

    /// <param name="availableWidth">可用宽度（不含 GridHost 左右外边距）；0 表示未知，用兜底列宽</param>
    /// <param name="availableHeight">可用高度（不含 GridHost 下外边距）；0 表示未知，用兜底行高</param>
    /// <param name="onCourseClick">点击课程卡时的回调（用于弹出课程详情）</param>
    public static void Render(Grid host, IReadOnlyList<IReadOnlyList<Block>> days,
        double availableWidth = 0, double availableHeight = 0,
        Action<Block, int>? onCourseClick = null)
    {
        host.Children.Clear();
        host.ColumnDefinitions.Clear();
        host.RowDefinitions.Clear();

        var dayWidth = StretchDayWidth(availableWidth);
        var rowHeight = StretchRowHeight(availableHeight);

        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumnWidth) });
        for (var i = 0; i < 7; i++)
        {
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dayWidth) });
        }

        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        for (var i = 0; i < PeriodClock.Count; i++)
        {
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowHeight) });
        }

        var res = CaptureResources(host);
        var today = TodayIndex();

        AddDayHeaders(host, today, res);
        AddTodayTint(host, today, res);
        AddTimeColumn(host, res);
        AddGridLines(host, res);
        AddCourses(host, days, res, onCourseClick);
    }

    private static RenderResources CaptureResources(FrameworkElement host)
    {
        var resources = Application.Current.Resources;
        var isDark = host.ActualTheme == ElementTheme.Dark;
        return new RenderResources(
            (Style)resources["DayHeaderStyle"],
            (Style)resources["DayHeaderTodayStyle"],
            (Style)resources["PeriodNumberStyle"],
            (Style)resources["TimeLabelStyle"],
            (Style)resources["CourseCardButtonStyle"],
            (Style)resources["CellTitleStyle"],
            (Style)resources["CellSubtitleStyle"],
            (Brush)resources["SubtleFillColorTertiaryBrush"],
            (Brush)resources["DividerStrokeColorDefaultBrush"],
            (Brush)resources["SystemFillColorCriticalBrush"],
            isDark);
    }

    private static int TodayIndex() => ((int)DateTime.Now.DayOfWeek + 6) % 7;

    /// <summary>7 列平分可用宽度（窗口变大时撑满），窗口太窄时保持可读的最小列宽并横向滚动</summary>
    private static double StretchDayWidth(double availableWidth)
    {
        if (availableWidth <= 0) return DayColumnWidth;
        var stretched = (availableWidth - TimeColumnWidth) / 7.0;
        return Math.Clamp(stretched, MinDayColumnWidth, MaxDayColumnWidth);
    }

    /// <summary>12 节平分可用高度（窗口变高时撑满），窗口太矮时保持最小行高并纵向滚动</summary>
    private static double StretchRowHeight(double availableHeight)
    {
        if (availableHeight <= 0) return PeriodRowHeight;
        var stretched = (availableHeight - HeaderHeight) / PeriodClock.Count;
        return Math.Clamp(stretched, MinPeriodRowHeight, MaxPeriodRowHeight);
    }

    private static void AddDayHeaders(Grid host, int today, RenderResources res)
    {
        for (var d = 0; d < 7; d++)
        {
            var label = new TextBlock
            {
                Text = DayCourses.DayName(d),
                Style = d == today ? res.DayHeaderToday : res.DayHeader,
            };
            Grid.SetColumn(label, d + 1);
            Grid.SetRow(label, 0);
            host.Children.Add(label);
        }
    }

    private static void AddTodayTint(Grid host, int today, RenderResources res)
    {
        var tint = new Border
        {
            Background = res.TodayTint,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(2, 2, 2, 2),
        };
        Grid.SetColumn(tint, today + 1);
        Grid.SetRow(tint, 1);
        Grid.SetRowSpan(tint, PeriodClock.Count);
        host.Children.Add(tint);
    }

    private static void AddTimeColumn(Grid host, RenderResources res)
    {
        for (var p = 0; p < PeriodClock.Count; p++)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var periodText = new TextBlock
            {
                Text = (p + 1).ToString("00"),
                Style = res.PeriodNumber,
            };
            Typography.SetNumeralAlignment(periodText, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
            stack.Children.Add(periodText);

            var timeText = new TextBlock
            {
                Text = PeriodClock.StartText(p + 1) ?? "",
                Style = res.TimeLabel,
                // 时间比节次号小一号（对齐 Linux 端）：行头的主次关系是「节次 > 时间」
                FontSize = 10,
            };
            Typography.SetNumeralAlignment(timeText, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
            stack.Children.Add(timeText);

            Grid.SetColumn(stack, 0);
            Grid.SetRow(stack, p + 1);
            host.Children.Add(stack);
        }
    }

    private static void AddGridLines(Grid host, RenderResources res)
    {
        for (var r = 1; r <= PeriodClock.Count; r++)
        {
            var line = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = res.GridLine,
                Opacity = 0.7,
            };
            Grid.SetRow(line, r);
            Grid.SetColumn(line, 0);
            Grid.SetColumnSpan(line, 8);
            host.Children.Add(line);
        }

        for (var c = 1; c < 7; c++)
        {
            var line = new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = res.GridLine,
                Opacity = 0.7,
            };
            Grid.SetColumn(line, c);
            Grid.SetRow(line, 0);
            Grid.SetRowSpan(line, PeriodClock.Count + 1);
            host.Children.Add(line);
        }
    }

    private static void AddCourses(Grid host, IReadOnlyList<IReadOnlyList<Block>> days,
        RenderResources res, Action<Block, int>? onCourseClick)
    {
        for (var day = 0; day < days.Count; day++)
        {
            var dayBlocks = days[day];
            for (var i = 0; i < dayBlocks.Count; i++)
            {
                var block = dayBlocks[i];
                var conflicts = FindConflicts(dayBlocks, i);
                var button = new Button
                {
                    Style = res.CourseCardButton,
                    Margin = new Thickness(3, 2, 3, 2),
                    Content = BuildCourseContent(block, conflicts.Count > 0, res),
                };

                if (onCourseClick is not null)
                {
                    var capturedDay = day;
                    button.Click += (_, _) => onCourseClick(block, capturedDay);
                }

                var conflictText = conflicts.Count > 0 ? $"，与 {string.Join("、", conflicts)} 冲突" : "";
                AutomationProperties.SetName(button,
                    $"{block.Name}，{DayCourses.DayName(day)} 第 {block.Start} 至 {block.End} 节" +
                    (string.IsNullOrEmpty(block.Room) ? "" : $"，{block.Room}") + conflictText);
                ToolTipService.SetToolTip(button, BuildTooltip(block, day, conflicts));

                Grid.SetColumn(button, day + 1);
                Grid.SetRow(button, block.Start);
                Grid.SetRowSpan(button, Math.Max(1, block.End - block.Start + 1));
                host.Children.Add(button);
            }
        }
    }

    private static List<string> FindConflicts(IReadOnlyList<Block> blocks, int selfIndex)
    {
        var self = blocks[selfIndex];
        var conflicts = new List<string>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i == selfIndex) continue;
            var other = blocks[i];
            if (self.Start <= other.End && other.Start <= self.End &&
                !conflicts.Contains(other.Name))
            {
                conflicts.Add(other.Name);
            }
        }

        return conflicts;
    }

    private static string BuildTooltip(Block block, int day, IReadOnlyList<string> conflicts)
    {
        var parts = new List<string>
        {
            block.Name,
            $"{DayCourses.DayName(day)} {PeriodClock.RangeText(block.Start, block.End)}",
        };
        if (!string.IsNullOrEmpty(block.Room)) parts.Add(block.Room);
        if (!string.IsNullOrEmpty(block.Teacher)) parts.Add(block.Teacher);
        if (conflicts.Count > 0) parts.Add($"时间冲突：{string.Join("、", conflicts)}");
        return string.Join("\n", parts);
    }

    /// <summary>左侧 7px 课程色条（可见 5px）+ 课程名 + 教室 + 冲突红点</summary>
    private static Grid BuildCourseContent(Block block, bool hasConflict, RenderResources res)
    {
        var root = new Grid();
        // 7px 列扣掉左 2px 空隙后可见 5px；原先 3px 列只剩 1px，看起来是一根发丝线
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border
        {
            Background = new SolidColorBrush(ColorFor(block.Name, res.IsDark)),
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(2, 4, 0, 4),
        };
        Grid.SetColumn(bar, 0);
        root.Children.Add(bar);

        var text = new StackPanel { Margin = new Thickness(8, 6, 6, 6), Spacing = 2 };
        text.Children.Add(new TextBlock { Text = block.Name, Style = res.CellTitle });
        if (!string.IsNullOrWhiteSpace(block.Room))
        {
            text.Children.Add(new TextBlock { Text = block.Room, Style = res.CellSubtitle });
        }

        Grid.SetColumn(text, 1);
        root.Children.Add(text);

        if (hasConflict)
        {
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = res.ConflictBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0),
            };
            Grid.SetColumn(dot, 1);
            root.Children.Add(dot);
        }

        return root;
    }

    /// <summary>课程配色按课名哈希：同一门课在两端颜色一致（Android 侧也是这个规则）</summary>
    private static Color ColorFor(string name, bool isDark)
    {
        var hash = 0;
        foreach (var ch in name) hash = (hash * 31 + ch) & 0x7FFFFFFF;
        var palette = isDark ? DarkCourseColors : LightCourseColors;
        return palette[hash % palette.Length];
    }
}
