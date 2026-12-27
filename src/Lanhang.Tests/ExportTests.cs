using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 课表导出（.ics / .csv）与自建课程规则的单元测试。
/// 全部是纯函数：不联网、不碰文件系统。
/// </summary>
public class ExportTests
{
    [Fact]
    public void 自建课程按周次区间与单双周过滤()
    {
        var course = new LocalCourse { Name = "自习", WeekStart = 2, WeekEnd = 6, OddEven = "odd" };

        Assert.False(course.IsWeekValid(1)); // 早于区间
        Assert.True(course.IsWeekValid(3));  // 奇数周
        Assert.False(course.IsWeekValid(4)); // 偶数周
        Assert.True(course.IsWeekValid(5));
        Assert.False(course.IsWeekValid(7)); // 晚于区间
    }

    [Fact]
    public void ICS_连堂课合并后按周展开()
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-2"), new DateTime(2026, 2, 23), 1, 2, []);

        var ics = ScheduleExporter.BuildIcs(context);

        Assert.Contains("BEGIN:VCALENDAR", ics);
        Assert.Contains("SUMMARY:高等数学", ics);
        // 第 1 周与第 2 周各一个事件（1、2 节连堂已合并成一条）
        Assert.Equal(2, Count(ics, "BEGIN:VEVENT"));
        Assert.Contains("DTSTART:20260223T080000", ics); // 第 1 周周一
        Assert.Contains("DTEND:20260223T094000", ics);   // 第 2 节下课
        Assert.Contains("DTSTART:20260302T080000", ics); // 第 2 周周一
    }

    [Fact]
    public void ICS_单周只导出奇数周()
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-4", oddEven: "1"), new DateTime(2026, 2, 23), 1, 4, []);

        var ics = ScheduleExporter.BuildIcs(context);

        // 1-4 周里单周只有第 1、3 周
        Assert.Equal(2, Count(ics, "BEGIN:VEVENT"));
        Assert.Contains("DTSTART:20260223T080000", ics);
        Assert.Contains("DTSTART:20260309T080000", ics);
        Assert.DoesNotContain("20260302T080000", ics);
    }

    [Fact]
    public void ICS_包含自建课程()
    {
        var locals = new List<LocalCourse>
        {
            new() { Name = "自习", DayIndex = 2, Start = 5, End = 6, WeekStart = 1, WeekEnd = 1 },
        };
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-1"), new DateTime(2026, 2, 23), 1, 1, locals);

        var ics = ScheduleExporter.BuildIcs(context);

        Assert.Contains("SUMMARY:自习", ics);
        Assert.Contains("DTSTART:20260225T140000", ics); // 周三（第 1 周）第 5 节 14:00
    }

    [Fact]
    public void ICS_特殊字符被转义()
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-1", name: "数学,分析;实验"), new DateTime(2026, 2, 23), 1, 1, []);

        var ics = ScheduleExporter.BuildIcs(context);

        Assert.Contains("SUMMARY:数学\\,分析\\;实验", ics);
    }

    [Fact]
    public void CSV_表头与逐周明细()
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-2"), new DateTime(2026, 2, 23), 1, 2, []);

        var lines = ScheduleExporter.BuildCsv(context).TrimEnd().Split("\r\n");

        Assert.StartsWith("课程,教师,教室,星期,节次", lines[0]);
        Assert.Equal(3, lines.Length); // 表头 + 两周各一行
        Assert.Contains("高等数学,张三,A101,星期一,1-2,08:00,09:40,2026-02-23", lines[1]);
    }

    [Fact]
    public void CSV_逗号字段加引号()
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-1", name: "数学,分析"), new DateTime(2026, 2, 23), 1, 1, []);

        var lines = ScheduleExporter.BuildCsv(context).TrimEnd().Split("\r\n");

        Assert.Contains("\"数学,分析\"", lines[1]);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+CMD", "'+CMD")]
    [InlineData("-10", "'-10")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void CSV_防公式注入前置单引号(string name, string expected)
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-1", name: name), new DateTime(2026, 2, 23), 1, 1, []);

        var lines = ScheduleExporter.BuildCsv(context).TrimEnd().Split("\r\n");

        Assert.StartsWith(expected + ",", lines[1]);
    }

    [Fact]
    public void ICS_超长中文行按UTF8字节折叠()
    {
        var longName = string.Concat(Enumerable.Repeat("机器学习导论", 8));
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-1", name: longName), new DateTime(2026, 2, 23), 1, 1, []);

        var ics = ScheduleExporter.BuildIcs(context);
        Assert.Contains("\r\n ", ics);

        foreach (var line in ics.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(line) <= 75,
                $"ICS 行超过 75 字节：{line}");
        }
    }

    [Fact]
    public void ICS_独立回车被转义()
    {
        var context = new ScheduleExporter.Context(
            SampleData(weekRange: "1-1", name: "高等\r数学"), new DateTime(2026, 2, 23), 1, 1, []);

        var ics = ScheduleExporter.BuildIcs(context);

        Assert.Contains("SUMMARY:高等\\n数学", ics);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>周一 1、2 节各一条「高等数学」，用于验证连堂合并后的导出</summary>
    private static ScheduleData SampleData(string weekRange, string oddEven = "0", string name = "高等数学")
    {
        Course Course() => new()
        {
            Name = name,
            Teacher = "张三",
            Room = "A101",
            WeekRange = weekRange,
            OddEven = oddEven,
        };

        return new ScheduleData
        {
            TermId = "2025-2026-2",
            WeekInfo = new WeekInfo { CurrentWeek = "1", StartWeek = "1", EndWeek = "20" },
            Schedule =
            [
                new DaySchedule
                {
                    DayName = "星期一",
                    Periods =
                    [
                        new PeriodItem { PeriodName = "1", Courses = [Course()] },
                        new PeriodItem { PeriodName = "2", Courses = [Course()] },
                    ],
                },
            ],
        };
    }
}
