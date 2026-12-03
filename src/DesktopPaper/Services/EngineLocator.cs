using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DesktopPaper.Services;

/// <summary>Wallpaper Engine 安装信息与相关目录。</summary>
public sealed class EngineInfo
{
    public string EngineDir { get; init; } = "";
    public string ExePath { get; init; } = "";
    public string ConfigPath { get; init; } = "";
    public List<string> LibraryRoots { get; init; } = new();

    public bool IsValid => !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath) && File.Exists(ConfigPath);
}

public static class EngineLocator
{
    private const string WallpaperAppId = "431960";

    public static EngineInfo? Locate(string? manualDir)
    {
        if (!string.IsNullOrWhiteSpace(manualDir))
        {
            var manual = FromEngineDir(manualDir);
            if (manual is not null) return manual;
        }

        foreach (var steamRoot in SteamRoots())
        {
            foreach (var lib in Libraries(steamRoot))
            {
                var engine = Path.Combine(lib, "steamapps", "common", "wallpaper_engine");
                var info = FromEngineDir(engine, lib);
                if (info is not null) return info;
            }
        }
        return null;
    }

    /// <summary>从 engine 目录构造，steamLib 为所在 Steam 库（可空，若为空则尝试推断）。</summary>
    public static EngineInfo? FromEngineDir(string engineDir, string? steamLib = null)
    {
        engineDir = engineDir.TrimEnd('\\', '/');
        var exe64 = Path.Combine(engineDir, "wallpaper64.exe");
        var exe32 = Path.Combine(engineDir, "wallpaper32.exe");
        var config = Path.Combine(engineDir, "config.json");
        var exe = File.Exists(exe64) ? exe64 : File.Exists(exe32) ? exe32 : "";
        if (exe.Length == 0 || !File.Exists(config)) return null;

        var roots = new List<string>();
        // engineDir 形如 <lib>\steamapps\common\wallpaper_engine
        var steamy = steamLib ?? GuessSteamLib(engineDir);
        if (steamy is not null)
        {
            var workshop = Path.Combine(steamy, "steamapps", "workshop", "content", WallpaperAppId);
            if (Directory.Exists(workshop)) roots.Add(workshop);
        }

        return new EngineInfo
        {
            EngineDir = engineDir,
            ExePath = exe,
            ConfigPath = config,
            LibraryRoots = roots,
        };
    }

    private static string? GuessSteamLib(string engineDir)
    {
        var dir = new DirectoryInfo(engineDir);
        for (int i = 0; i < 4 && dir is not null; i++)
        {
            if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)) return dir.Parent?.FullName;
            dir = dir.Parent!;
        }
        return null;
    }

    public static List<string> SteamRoots()
    {
        var roots = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            var norm = Path.GetFullPath(p.Replace('/', '\\'));
            if (!roots.Contains(norm, StringComparer.OrdinalIgnoreCase)) roots.Add(norm);
        }

        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            Add(k?.GetValue("SteamPath") as string);
        }
        catch { /* ignore */ }

        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            Add(k?.GetValue("InstallPath") as string);
        }
        catch { /* ignore */ }

        return roots;
    }

    /// <summary>解析 libraryfolders.vdf，拿到所有 Steam 库目录。</summary>
    public static List<string> Libraries(string steamRoot)
    {
        var libs = new List<string> { steamRoot };
        try
        {
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) return libs;
            var text = File.ReadAllText(vdf);
            foreach (Match m in Regex.Matches(text, "\"path\"\\s*\"([^\"]+)\""))
            {
                var p = m.Groups[1].Value.Replace("\\\\", "\\");
                if (!libs.Contains(p, StringComparer.OrdinalIgnoreCase)) libs.Add(p);
            }
        }
        catch { /* ignore */ }
        return libs;
    }
}
