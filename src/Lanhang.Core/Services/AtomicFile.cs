using System.Text;

namespace Lanhang.Core.Services;

/// <summary>
/// 原子写文件：先写同目录临时文件再覆盖目标文件，降低崩溃/断电导致 JSON 损坏的概率。
/// </summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string content, Encoding? encoding = null)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, encoding ?? Encoding.UTF8);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 清理临时文件失败不覆盖原始写入错误。
            }

            throw;
        }
    }
}
