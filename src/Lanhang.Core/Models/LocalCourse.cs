using System.Text.Json.Serialization;
using Lanhang.Core.Domain;

namespace Lanhang.Core.Models;

/// <summary>
/// 自建课程（用户本地添加，与学校课表分开存）。
///
/// 周次 / 单双周口径与学校课程一致（见 <see cref="Course.IsWeekValid"/>）：
/// 周次区间闭区间，单双周按教学周奇偶判断。
/// </summary>
public sealed class LocalCourse
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    [JsonPropertyName("name")] public string Name { get; set; } = "";

    [JsonPropertyName("teacher")] public string Teacher { get; set; } = "";

    [JsonPropertyName("room")] public string Room { get; set; } = "";

    /// <summary>0 = 周一 … 6 = 周日</summary>
    [JsonPropertyName("day")] public int DayIndex { get; set; }

    [JsonPropertyName("start")] public int Start { get; set; } = 1;

    [JsonPropertyName("end")] public int End { get; set; } = 2;

    [JsonPropertyName("weekStart")] public int WeekStart { get; set; } = 1;

    [JsonPropertyName("weekEnd")] public int WeekEnd { get; set; } = 20;

    /// <summary>"" = 每周；"odd" = 单周；"even" = 双周</summary>
    [JsonPropertyName("oddEven")] public string OddEven { get; set; } = "";

    public bool IsWeekValid(int week) =>
        week >= WeekStart && week <= WeekEnd && OddEven switch
        {
            "odd" => week % 2 == 1,
            "even" => week % 2 == 0,
            _ => true,
        };

    /// <summary>转成与学校课程同一套渲染口径的 Block</summary>
    public Block ToBlock() => new(
        string.IsNullOrWhiteSpace(Name) ? "未命名课程" : Name.Trim(),
        Room?.Trim() ?? "",
        Start,
        End,
        Teacher?.Trim() ?? "");
}
