using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace Lanhang.Desktop.Converters;

/// <summary>bool → Visibility。true 显示、false 折叠。</summary>
public sealed partial class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is Visibility.Visible;
}

/// <summary>bool（是否为警告）→ InfoBar 的严重级别。</summary>
public sealed partial class BoolToInfoBarSeverityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is InfoBarSeverity.Warning;
}

/// <summary>非空字符串 → Visible。用于「有正文才显示那一行」。</summary>
public sealed partial class TextToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>bool 取反 → Visibility（true 隐藏、false 显示）</summary>
public sealed partial class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is not Visibility.Visible;
}

/// <summary>
/// string（URL） → ImageSource。
///
/// 🔴 必须有这个：`x:Bind` 是**编译期**绑定，`string` → `ImageSource` 不会自动转换，
/// 结果是 Source 静默为 null（界面空白但没有任何报错）。
/// 经典 `{Binding}` 反而能显示，因为它在运行时走类型转换器 —— 同一个 URL 在时间线能显示、
/// 在资料页显示不出来，就是这个区别造成的。
/// </summary>
public sealed partial class StringToImageSourceConverter : IValueConverter
{
    private static readonly HttpClient ImageClient = new() { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly ConcurrentDictionary<string, Lazy<Task<Uri?>>> Downloads = new();
    private static readonly ConditionalWeakTable<BitmapImage, string> RequestedUrls = new();

    public static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LanhangLite", "cache", "images");

    /// <summary>当前图片缓存占用的字节总数。</summary>
    public static long GetCacheSizeBytes()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory)) return 0;
            return new DirectoryInfo(CacheDirectory).GetFiles().Sum(f => f.Length);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>清空磁盘图片缓存，返回是否全部成功删除。</summary>
    public static bool ClearCache()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory)) return true;
            var ok = true;
            foreach (var file in Directory.GetFiles(CacheDirectory))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    ok = false;
                }
            }

            return ok;
        }
        catch
        {
            return false;
        }
    }

    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url)) return null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

        var image = new BitmapImage();
        if (int.TryParse(parameter as string, NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            && width > 0)
        {
            // 设置 Source 前限制解码宽度，避免列表缩略图按原图尺寸占用解码内存。
            image.DecodePixelWidth = width;
        }

        if (uri.IsFile || uri.Scheme.Equals("ms-appx", StringComparison.OrdinalIgnoreCase))
        {
            image.UriSource = uri;
            return image;
        }

        if (uri.Scheme is not ("http" or "https")) return null;

        RequestedUrls.AddOrUpdate(image, uri.AbsoluteUri);
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        _ = LoadCachedAsync(image, uri, dispatcher);
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();

    private static async Task LoadCachedAsync(BitmapImage image, Uri source, DispatcherQueue? dispatcher)
    {
        var expectedUrl = source.AbsoluteUri;
        try
        {
            var cached = await ResolveCachedUriAsync(source).ConfigureAwait(false);
            if (dispatcher is null) return;

            dispatcher.TryEnqueue(() =>
            {
                if (RequestedUrls.TryGetValue(image, out var current) &&
                    string.Equals(current, expectedUrl, StringComparison.Ordinal))
                {
                    image.UriSource = cached ?? source;
                }
            });
        }
        catch
        {
            // 缓存路径失败时回退原始 URI；图片问题不影响动态正文或其他图片加载。
            dispatcher?.TryEnqueue(() =>
            {
                if (RequestedUrls.TryGetValue(image, out var current) &&
                    string.Equals(current, expectedUrl, StringComparison.Ordinal))
                {
                    image.UriSource = source;
                }
            });
        }
    }

    private static async Task<Uri?> ResolveCachedUriAsync(Uri source)
    {
        var directory = CacheDirectory;
        Directory.CreateDirectory(directory);

        var key = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.AbsoluteUri)));
        var cached = FindCachedFile(directory, key);
        if (cached is not null) return new Uri(cached);

        var lazy = Downloads.GetOrAdd(key, _ => new Lazy<Task<Uri?>>(() => DownloadAsync(source, directory, key)));
        try
        {
            return await lazy.Value.ConfigureAwait(false);
        }
        finally
        {
            if (Downloads.TryGetValue(key, out var current) && ReferenceEquals(current, lazy))
            {
                Downloads.TryRemove(key, out _);
            }
        }
    }

    private static string? FindCachedFile(string directory, string key)
    {
        foreach (var extension in new[] { ".jpg", ".png", ".webp", ".gif", ".bmp" })
        {
            var path = Path.Combine(directory, key + extension);
            if (File.Exists(path)) return path;
        }

        return null;
    }

    private static async Task<Uri?> DownloadAsync(Uri source, string directory, string key)
    {
        using var response = await ImageClient.GetAsync(source, HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > 32 * 1024 * 1024) return null;

        var extension = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            _ => ExtensionFromUri(source),
        };

        var path = Path.Combine(directory, key + extension);
        if (File.Exists(path)) return new Uri(path);

        var temp = path + ".tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                             81920, useAsync: true))
            {
                await response.Content.CopyToAsync(output).ConfigureAwait(false);
            }

            var length = new FileInfo(temp).Length;
            if (length > 32L * 1024 * 1024)
            {
                File.Delete(temp);
                return null;
            }

            File.Move(temp, path, overwrite: true);
            TrimCacheWhenNeeded(directory);
            return new Uri(path);
        }
        catch
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
            }

            return null;
        }
    }

    private static string ExtensionFromUri(Uri source)
    {
        var extension = Path.GetExtension(source.AbsolutePath).ToLowerInvariant();
        return extension is ".jpg" or ".png" or ".webp" or ".gif" or ".bmp" ? extension : ".jpg";
    }

    private static long _lastTrimUtcTicks;

    private static void TrimCacheWhenNeeded(string directory)
    {
        var now = DateTime.UtcNow.Ticks;
        var previous = Interlocked.Read(ref _lastTrimUtcTicks);
        if (now - previous < TimeSpan.FromMinutes(10).Ticks
            || Interlocked.CompareExchange(ref _lastTrimUtcTicks, now, previous) != previous)
        {
            return;
        }

        const long maxBytes = 192L * 1024 * 1024;
        var expireBefore = DateTime.UtcNow.AddDays(-30);
        var files = new DirectoryInfo(directory).GetFiles()
            .Where(file => !file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.LastAccessTimeUtc)
            .ToList();
        var total = files.Sum(file => file.Length);
        foreach (var file in files)
        {
            var expired = file.LastAccessTimeUtc < expireBefore;
            if (!expired && total <= maxBytes) break;
            try
            {
                total -= file.Length;
                file.Delete();
            }
            catch
            {
                // 正在被读取或目录不可写时跳过，后续轮次再清理。
            }
        }
    }
}

/// <summary>按数值成绩等级选择系统语义色；非数字成绩沿用次要文字色。</summary>
public sealed partial class GradeScoreForegroundConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var key = value switch
        {
            double score when score >= 90 => "SystemFillColorSuccessBrush",
            double score when score >= 80 => "AccentTextFillColorPrimaryBrush",
            double score when score >= 60 => "SystemFillColorCautionBrush",
            double => "SystemFillColorCriticalBrush",
            _ => "TextFillColorSecondaryBrush",
        };

        return Application.Current.Resources.TryGetValue(key, out var brush) ? brush : null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
