using System.Text;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;

namespace Lanhang.Core.Services;

/// <summary>
/// 课表导出：.ics（导入 Outlook / 手机日历）与 .csv（Excel / 打印）。
///
/// 两条都复用 <see cref="DayCourses.Of"/> 的合并口径，保证导出结果与界面所见一致：
/// 同一门连堂课在导出里同样是一条（一个 VEVENT / 一行 CSV），
/// 而不是把服务端的逐节记录原样倒出来。
///
/// 时间按「浮动本地时间」写入（不带 TZID / Z）：国内全境同一时区，
/// 写死 Asia/Shanghai 反而会在其他时区机器上显示错位。
/// </summary>
public static class ScheduleExporter
{
    /// <summary>导出上下文：数据 + 第 1 周周一 + 学期周次区间 + 自建课程</summary>
    public sealed record Context(
        ScheduleData Data,
        DateTime MondayOfWeek1,
        int StartWeek,
        int EndWeek,
        IReadOnlyList<LocalCourse> LocalCourses);

    private sealed record Item(DateTime Date, int DayIndex, Block Block);

    /// <summary>生成 .ics 文本（RFC 5545 的 VCALENDAR，逐周展开）</summary>
    public static string BuildIcs(Context ctx)
    {
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//Lanhang Lite//Schedule//CN\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("METHOD:PUBLISH\r\n");
        sb.Append("X-WR-CALNAME:蓝航课表\r\n");

        var stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");

        foreach (var item in Collect(ctx))
        {
            var start = item.Date + (PeriodClock.Start(item.Block.Start) ?? new TimeOnly(8, 0)).ToTimeSpan();
            var end = item.Date + (PeriodClock.End(item.Block.End) ?? new TimeOnly(8, 45)).ToTimeSpan();

            sb.Append("BEGIN:VEVENT\r\n");
            sb.Append("UID:").Append(StableHash(item)).Append('-')
                .Append(item.Date.ToString("yyyyMMdd")).Append("@lanhang-lite\r\n");
            sb.Append("DTSTAMP:").Append(stamp).Append("\r\n");
            sb.Append("DTSTART:").Append(start.ToString("yyyyMMddTHHmmss")).Append("\r\n");
            sb.Append("DTEND:").Append(end.ToString("yyyyMMddTHHmmss")).Append("\r\n");
            sb.Append("SUMMARY:").Append(Escape(item.Block.Name)).Append("\r\n");

            if (!string.IsNullOrWhiteSpace(item.Block.Room))
            {
                sb.Append("LOCATION:").Append(Escape(item.Block.Room)).Append("\r\n");
            }

            if (!string.IsNullOrWhiteSpace(item.Block.Teacher))
            {
                sb.Append("DESCRIPTION:").Append(Escape(item.Block.Teacher)).Append("\r\n");
            }

            sb.Append("END:VEVENT\r\n");
        }

        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    /// <summary>生成 CSV 文本（含表头；写入文件时用带 BOM 的 UTF-8，Excel 才认中文）</summary>
    public static string BuildCsv(Context ctx)
    {
        var sb = new StringBuilder();
        sb.Append("课程,教师,教室,星期,节次,开始,结束,日期\r\n");

        foreach (var item in Collect(ctx))
        {
            var start = PeriodClock.StartText(item.Block.Start) ?? "";
            var end = PeriodClock.EndText(item.Block.End) ?? "";
            var periods = item.Block.Start == item.Block.End
                ? item.Block.Start.ToString()
                : $"{item.Block.Start}-{item.Block.End}";

            sb.Append(CsvEscape(item.Block.Name)).Append(',')
                .Append(CsvEscape(item.Block.Teacher)).Append(',')
                .Append(CsvEscape(item.Block.Room)).Append(',')
                .Append(DayCourses.DayName(item.DayIndex)).Append(',')
                .Append(periods).Append(',')
                .Append(start).Append(',')
                .Append(end).Append(',')
                .Append(item.Date.ToString("yyyy-MM-dd")).Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>逐周 × 逐天收集合并后的课（与课表网格同一份 DayCourses 口径）</summary>
    private static List<Item> Collect(Context ctx)
    {
        var items = new List<Item>();
        var from = Math.Min(ctx.StartWeek, ctx.EndWeek);
        var to = Math.Max(ctx.StartWeek, ctx.EndWeek);
        var locals = ctx.LocalCourses ?? Array.Empty<LocalCourse>();

        for (var week = from; week <= to; week++)
        {
            var localBlocks = locals.Where(c => c.IsWeekValid(week)).Select(c => c.ToBlock()).ToList();

            for (var day = 0; day < 7; day++)
            {
                foreach (var block in DayCourses.Of(ctx.Data, day, week, localBlocks))
                {
                    items.Add(new Item(ctx.MondayOfWeek1.AddDays(7 * (week - 1) + day), day, block));
                }
            }
        }

        return items;
    }

    /// <summary>UID 里的稳定哈希：同一门课每次导出得到相同前缀，重复导入不会翻倍</summary>
    private static string StableHash(Item item)
    {
        var seed = $"{item.Block.Name}|{item.Block.Room}|{item.Block.Start}|{item.Block.End}|{item.DayIndex}";
        var hash = 2166136261u;
        foreach (var ch in seed)
        {
            hash = (hash ^ ch) * 16777619u;
        }

        return hash.ToString("x8");
    }

    /// <summary>RFC 5545 文本转义：反斜杠、分号、逗号、换行</summary>
    private static string Escape(string text) => text
        .Replace("\\", "\\\\")
        .Replace(";", "\\;")
        .Replace(",", "\\,")
        .Replace("\r\n", "\\n")
        .Replace("\n", "\\n");

    private static string CsvEscape(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
        {
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        return text;
    }
}
