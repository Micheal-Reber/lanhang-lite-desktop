using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lanhang.Core.Services;

/// <summary>
/// 键值存储：一个 JSON 文件，替代 Android 的 SharedPreferences。
///
/// 桌面端的路径是 %LOCALAPPDATA%\LanhangLite\store.json（每个用户一份，不随程序目录走）。
/// 写入后立刻落盘：这个应用随时可能被任务栏图标关掉，不能等退出时再存。
/// </summary>
public sealed class AppStore
{
    private readonly object _lock = new();
    private readonly string _path;
    private JsonObject _root;

    public AppStore(string? directory = null)
    {
        var dir = directory ?? DefaultDirectory();
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "store.json");
        _root = Load(_path);
    }

    public static string DefaultDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LanhangLite");

    public string FilePath => _path;

    private static JsonObject Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new JsonObject();
            var text = File.ReadAllText(path);
            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch
        {
            // 文件损坏就当空的：宁可让用户重新登录，也不要启动时崩在解析上
            return new JsonObject();
        }
    }

    private void Flush()
    {
        var tempPath = _path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, _root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempPath, _path, overwrite: true);
        }
        catch
        {
            // 磁盘满/权限问题：静默失败，和 SharedPreferences.apply() 的语义一致
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 清理临时文件失败不覆盖原始写入错误。
            }
        }
    }

    public string GetString(string key, string fallback = "")
    {
        lock (_lock)
        {
            return _root.TryGetPropertyValue(key, out var node) && node is not null
                ? node.GetValueKind() switch
                {
                    JsonValueKind.String => node.GetValue<string>(),
                    _ => node.ToJsonString(),
                }
                : fallback;
        }
    }

    public long GetLong(string key, long fallback = 0)
    {
        lock (_lock)
        {
            if (!_root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
            return node.GetValueKind() switch
            {
                JsonValueKind.Number => node.GetValue<long>(),
                JsonValueKind.String => long.TryParse(node.GetValue<string>(), out var v) ? v : fallback,
                _ => fallback,
            };
        }
    }

    public int GetInt(string key, int fallback = 0) => (int)GetLong(key, fallback);

    public bool GetBool(string key, bool fallback = false)
    {
        lock (_lock)
        {
            if (!_root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
            return node.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback,
            };
        }
    }

    public void Set(string key, string value)
    {
        lock (_lock)
        {
            _root[key] = value;
            Flush();
        }
    }

    public void Set(string key, long value)
    {
        lock (_lock)
        {
            _root[key] = value;
            Flush();
        }
    }

    public void Set(string key, bool value)
    {
        lock (_lock)
        {
            _root[key] = value;
            Flush();
        }
    }

    /// <summary>一次性写入一组字符串值，避免登录态更新时反复序列化整份文件。</summary>
    public void SetMany(IEnumerable<KeyValuePair<string, string>> values)
    {
        lock (_lock)
        {
            foreach (var (key, value) in values)
            {
                _root[key] = value;
            }

            Flush();
        }
    }

    /// <summary>一次性移除一组键，避免退出登录时重复重写文件。</summary>
    public void RemoveMany(IEnumerable<string> keys)
    {
        lock (_lock)
        {
            foreach (var key in keys)
            {
                _root.Remove(key);
            }

            Flush();
        }
    }

    public void Remove(string key)
    {
        lock (_lock)
        {
            _root.Remove(key);
            Flush();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _root = new JsonObject();
            Flush();
        }
    }

    public bool Contains(string key)
    {
        lock (_lock)
        {
            return _root.ContainsKey(key);
        }
    }

    /// <summary>整份快照，调试与导出用</summary>
    public string Dump()
    {
        lock (_lock)
        {
            return _root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
    }
}
