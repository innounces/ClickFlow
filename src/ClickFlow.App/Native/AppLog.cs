using System.IO;
using System.Text;

namespace ClickFlow.App.Native;

/// <summary>轻量本地错误日志，写入 %LocalAppData%\ClickFlow\logs\error.log。</summary>
internal static class AppLog
{
    private static readonly object Sync = new();

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ClickFlow", "logs", "error.log");

    public static void Error(string context, Exception ex)
    {
        try
        {
            lock (Sync)
            {
                string? dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 1024 * 1024)
                {
                    string backup = LogPath + ".old";
                    File.Copy(LogPath, backup, overwrite: true);
                    File.WriteAllText(LogPath, string.Empty, Encoding.UTF8);
                }
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {context}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}";
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志写入失败不影响程序运行
        }
    }
}
