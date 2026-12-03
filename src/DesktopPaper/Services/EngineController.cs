using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DesktopPaper.Models;

namespace DesktopPaper.Services;

public readonly record struct ApplyResult(bool Ok, string Message);

/// <summary>通过 Wallpaper Engine 命令行接口加载壁纸。</summary>
public sealed class EngineController
{
    private readonly EngineInfo _engine;

    public EngineController(EngineInfo engine) => _engine = engine;

    public EngineInfo Engine => _engine;

    private static readonly string[] ProcessNames = { "wallpaper64", "wallpaper32" };

    public bool IsRunning()
    {
        foreach (var name in ProcessNames)
        {
            try
            {
                var ps = Process.GetProcessesByName(name);
                if (ps.Length > 0)
                {
                    foreach (var p in ps) p.Dispose();
                    return true;
                }
            }
            catch { /* ignore */ }
        }
        return false;
    }

    public bool EnsureRunning(int timeoutMs = 12000)
    {
        if (IsRunning()) return true;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _engine.ExePath,
                UseShellExecute = true,
            });
        }
        catch
        {
            return false;
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(400);
            if (IsRunning())
            {
                Thread.Sleep(1200); // 等主进程把桌面层拉起来
                return true;
            }
        }
        return IsRunning();
    }

    /// <summary>把壁纸加载到指定显示器。</summary>
    public ApplyResult Apply(WallpaperItem item, int monitorIndex)
    {
        if (!EnsureRunning()) return new ApplyResult(false, "Wallpaper Engine 没有运行，且自动启动失败");

        var first = RunControl(item.LaunchPath, monitorIndex);
        if (first.Ok && Verify(item, monitorIndex)) return first;

        // 某些类型对 project.json 不买账时，退回项目内的媒体文件
        if (!string.IsNullOrEmpty(item.MediaPath) && File.Exists(item.MediaPath))
        {
            var second = RunControl(item.MediaPath!, monitorIndex);
            if (second.Ok && Verify(item, monitorIndex)) return second;
        }

        return first with { Ok = false, Message = first.Ok ? "壁纸没有切换成功（引擎未响应）" : first.Message };
    }

    private ApplyResult RunControl(string path, int monitorIndex)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _engine.ExePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add("-control");
            psi.ArgumentList.Add("openWallpaper");
            psi.ArgumentList.Add("-file");
            psi.ArgumentList.Add(path);
            if (monitorIndex > 0)
            {
                psi.ArgumentList.Add("-monitor");
                psi.ArgumentList.Add(monitorIndex.ToString());
            }

            using var p = Process.Start(psi);
            if (p is null) return new ApplyResult(false, "无法启动 wallpaper64.exe");
            if (!p.WaitForExit(20000))
            {
                try { p.Kill(true); } catch { /* ignore */ }
                return new ApplyResult(false, "Wallpaper Engine 响应超时");
            }
            return new ApplyResult(true, "");
        }
        catch (Exception ex)
        {
            return new ApplyResult(false, "调用引擎失败：" + ex.Message);
        }
    }

    private bool Verify(WallpaperItem item, int monitorIndex, int tries = 4)
    {
        for (int i = 0; i < tries; i++)
        {
            var id = CurrentFolderId(monitorIndex);
            if (string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase)) return true;
            Thread.Sleep(350);
        }
        return false;
    }

    /// <summary>当前显示器上正在显示的壁纸目录名（通常是创意工坊 id）。</summary>
    public string? CurrentFolderId(int monitorIndex)
    {
        var current = CurrentWallpapers();
        if (current.Count == 0) return null;
        string? file = null;
        var key = "Monitor" + monitorIndex;
        if (current.TryGetValue(key, out var exact)) file = exact;
        else file = current.Values.FirstOrDefault();
        if (string.IsNullOrEmpty(file)) return null;
        var dir = Path.GetDirectoryName(file.Replace('/', '\\'));
        return dir is null ? null : Path.GetFileName(dir);
    }

    /// <summary>读取 config.json 里各显示器当前壁纸文件路径。</summary>
    public Dictionary<string, string> CurrentWallpapers()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var fs = new FileStream(_engine.ConfigPath, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var doc = JsonDocument.Parse(fs);

                    JsonElement? user = null;
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                        if (!prop.Value.TryGetProperty("general", out _)) continue;
                        user ??= prop.Value;
                        if (prop.Name.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase))
                        {
                            user = prop.Value;
                            break;
                        }
                    }
                    if (user is null) return map;

                    if (!user.Value.TryGetProperty("general", out var general)) return map;
                    if (!general.TryGetProperty("wallpaperconfig", out var wc)) return map;
                    if (!wc.TryGetProperty("selectedwallpapers", out var sel)) return map;
                    foreach (var m in sel.EnumerateObject())
                    {
                        if (m.Value.ValueKind == JsonValueKind.Object &&
                            m.Value.TryGetProperty("file", out var f) &&
                            f.ValueKind == JsonValueKind.String)
                        {
                            map[m.Name] = f.GetString() ?? "";
                        }
                    }
                    return map;
                }
                catch (IOException)
                {
                    Thread.Sleep(120);
                }
            }
        }
        catch { /* ignore */ }
        return map;
    }
}
