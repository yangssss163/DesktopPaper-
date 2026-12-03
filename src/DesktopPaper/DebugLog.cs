using System.IO;

namespace DesktopPaper;

/// <summary>极简日志：只记录启动、切换、失败，方便排查「为什么没换」。</summary>
internal static class DebugLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 256 * 1024;

    private static string Dir => Services.SettingsStore.Dir;

    public static string FilePath => Path.Combine(Dir, "activity.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                var file = FilePath;
                var info = new FileInfo(file);
                if (info.Exists && info.Length > MaxBytes) File.Delete(file);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}\r\n");
            }
        }
        catch
        {
            // 记日志失败不影响主流程
        }
    }
}
