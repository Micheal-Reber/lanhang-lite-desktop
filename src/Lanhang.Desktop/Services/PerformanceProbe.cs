using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.Services;

/// <summary>
/// Opt-in local performance marks for repeatable desktop measurements.
/// Enable with --perf; entries contain timings and host names only.
/// </summary>
internal static class PerformanceProbe
{
    private static readonly object Gate = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static bool _enabled;

    public static bool Enabled => _enabled;

    public static void BeginStartup()
    {
        _enabled = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--perf", StringComparison.OrdinalIgnoreCase));
        if (_enabled) Write("startup.begin");
    }

    public static void Mark(string name) => Write(name);

    public static void RecordNetwork(string entry) => Write("http " + entry);

    public static void RecordElapsed(string name, long startedAt)
    {
        if (!_enabled) return;
        Write($"{name} elapsedMs={Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0.0}");
    }

    private static void Write(string entry)
    {
        if (!_enabled) return;

        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LanhangLite");
            Directory.CreateDirectory(directory);
            var line = $"{DateTimeOffset.Now:O} +{Clock.Elapsed.TotalMilliseconds:0.0}ms {entry}{Environment.NewLine}";
            lock (Gate)
            {
                File.AppendAllText(Path.Combine(directory, "performance.log"), line);
            }
        }
        catch
        {
            // Diagnostics must never affect normal app behavior.
        }
    }
}
