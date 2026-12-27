using System.Text.Json;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;

namespace Lanhang.Core.Services;

/// <summary>
/// 自建课程的存储：AppStore 里一个 JSON 字符串键，读写都过内存缓存。
///
/// 与学校课表分开存的原因：服务端刷新课表不该覆盖用户自己加的课，
/// 学校课程下发的周次规则也与自建课程不同源（见 windows-port-research.md §4）。
/// </summary>
public sealed class LocalCourseStore
{
    private const string StoreKey = "localCourses";

    private readonly AppStore _store;
    private readonly object _lock = new();
    private List<LocalCourse>? _cache;

    public LocalCourseStore(AppStore store) => _store = store;

    public IReadOnlyList<LocalCourse> All()
    {
        lock (_lock)
        {
            return LoadLocked().ToList();
        }
    }

    public void Add(LocalCourse course)
    {
        lock (_lock)
        {
            var list = new List<LocalCourse>(LoadLocked()) { course };
            SaveLocked(list);
        }
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            SaveLocked(LoadLocked().Where(c => c.Id != id));
        }
    }

    /// <summary>该周生效的自建课程块（与学校课程同一套 Block 口径，供 DayCourses 合并）</summary>
    public IReadOnlyList<Block> BlocksFor(int week)
    {
        lock (_lock)
        {
            return LoadLocked().Where(c => c.IsWeekValid(week)).Select(c => c.ToBlock()).ToList();
        }
    }

    private List<LocalCourse> LoadLocked()
    {
        if (_cache is not null) return _cache;

        try
        {
            var raw = _store.GetString(StoreKey);
            _cache = string.IsNullOrWhiteSpace(raw)
                ? new List<LocalCourse>()
                : JsonSerializer.Deserialize<List<LocalCourse>>(raw, RceJson.Options) ?? new List<LocalCourse>();
        }
        catch
        {
            // 存储损坏就当没有：宁可少几门自建课，也不要让课表页崩掉
            _cache = new List<LocalCourse>();
        }

        return _cache;
    }

    private void SaveLocked(IEnumerable<LocalCourse> items)
    {
        _cache = items.ToList();
        _store.Set(StoreKey, JsonSerializer.Serialize(_cache, RceJson.Options));
    }
}
