using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 补齐核心层的纯逻辑与存储边界单测：FeedContentParser、MediaUploadService.ResolveUrl、
/// AppStore、LocalCourseStore、PeriodClock。
/// </summary>
public sealed class CoreCoverageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lh-core-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void FeedContentParser_单次解析正文与去重媒体()
    {
        const string content = """
            {"text":"你好世界","media":[{"url":"https://a/1.jpg"},{"media_url":"https://a/2.jpg"},{"file_url":"https://a/1.jpg"}]}
            """;

        var (text, media) = FeedContentParser.Parse(content);

        Assert.Equal("你好世界", text);
        Assert.Equal(["https://a/1.jpg", "https://a/2.jpg"], media);
        Assert.Equal("你好世界", FeedContentParser.Text(content));
        Assert.Equal(["https://a/1.jpg", "https://a/2.jpg"], FeedContentParser.Media(content));
    }

    [Fact]
    public void FeedContentParser_非Json回退为纯正文()
    {
        var (text, media) = FeedContentParser.Parse("老动态纯文本");

        Assert.Equal("老动态纯文本", text);
        Assert.Empty(media);
    }

    [Fact]
    public void FeedContentParser_空内容返回空()
    {
        var (text, media) = FeedContentParser.Parse(null);

        Assert.Equal("", text);
        Assert.Empty(media);
    }

    [Fact]
    public void MediaUpload_ResolveUrl_支持完整地址与拼接()
    {
        Assert.Equal(
            "https://cdn.example.com/full.jpg",
            MediaUploadService.ResolveUrl("""{"rc_url":{"type":1,"path":"https://cdn.example.com/full.jpg"}}""",
                "https://fallback.example.com", "a.jpg"));

        Assert.Equal(
            "https://dl.example.com/img/1.jpg",
            MediaUploadService.ResolveUrl("""{"rc_url":{"type":0,"path":"/img/1.jpg"}}""",
                "https://dl.example.com/", "a.jpg"));

        Assert.Equal(
            "https://dl.example.com/fallback.jpg",
            MediaUploadService.ResolveUrl("not-json", "https://dl.example.com/", "fallback.jpg"));

        Assert.Throws<ApiException>(() =>
            MediaUploadService.ResolveUrl("not-json", null, "fallback.jpg"));
    }

    [Fact]
    public void AppStore_读写批量操作与损坏恢复()
    {
        var store = new AppStore(_dir);
        store.Set("longKey", 1234567890123L);
        store.Set("boolKey", true);
        store.SetMany(new Dictionary<string, string> { ["k1"] = "v1", ["k2"] = "v2" });

        Assert.Equal(1234567890123L, store.GetLong("longKey"));
        Assert.True(store.GetBool("boolKey"));
        Assert.Equal("v1", store.GetString("k1"));
        Assert.True(store.Contains("k2"));

        store.RemoveMany(["k1", "k2"]);
        Assert.False(store.Contains("k1"));
        Assert.False(store.Contains("k2"));

        File.WriteAllText(store.FilePath, "{corrupt json");
        var recovered = new AppStore(_dir);
        Assert.Equal("", recovered.GetString("k1"));
    }

    [Fact]
    public void LocalCourseStore_增删与按周过滤()
    {
        var store = new AppStore(_dir);
        var local = new LocalCourseStore(store);

        var course = new LocalCourse
        {
            Name = "晚自习",
            DayIndex = 1,
            Start = 9,
            End = 10,
            WeekStart = 1,
            WeekEnd = 4,
            OddEven = "even",
        };
        local.Add(course);

        Assert.Empty(local.BlocksFor(1));
        Assert.Single(local.BlocksFor(2));

        var reloaded = new LocalCourseStore(new AppStore(_dir));
        Assert.Single(reloaded.All());

        reloaded.Remove(course.Id);
        Assert.Empty(reloaded.All());
    }

    [Fact]
    public void PeriodClock_区间文本与越界返回空()
    {
        Assert.Equal("08:00-09:40", PeriodClock.RangeText(1, 2));
        Assert.Null(PeriodClock.StartText(0));
        Assert.Null(PeriodClock.EndText(99));
    }
}
