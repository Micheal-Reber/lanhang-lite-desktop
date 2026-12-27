using System;
using System.IO;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 崩溃与未处理异常的落盘记录。
///
/// 为什么必须有：未打包 WinUI 应用在 `OnLaunched` 里抛异常时，表现往往是
/// **进程还在、窗口没有**（或干脆静默退出），用户只会说「打不开」，
/// 没有任何线索。把堆栈写到 %LOCALAPPDATA% 是唯一能自证的方式。
/// </summary>
public static class CrashLog
{
    private const long MaxBytes = 2L * 1024 * 1024;
    private static readonly object WriteLock = new();

    public static string FilePath => Path.Combine(StoragePaths.DefaultRoot(), "crash.log");

    public static void Write(string context, Exception? exception)
    {
        try
        {
            var directory = StoragePaths.DefaultRoot();
            var path = FilePath;
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}\n{exception}\n\n";

            lock (WriteLock)
            {
                Directory.CreateDirectory(directory);
                if (File.Exists(path) && new FileInfo(path).Length >= MaxBytes)
                {
                    var backup = path + ".1";
                    File.Move(path, backup, overwrite: true);
                }

                File.AppendAllText(path, text);
            }
        }
        catch
        {
            // 记日志失败不能再抛，否则就成死循环了
        }
    }
}
