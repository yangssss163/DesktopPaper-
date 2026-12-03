using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopPaper.Models;

namespace DesktopPaper.Services;

public sealed class ScanResult
{
    public List<WallpaperItem> Items { get; } = new();
    public List<string> Roots { get; } = new();
    public string? Error { get; set; }
}

public static class LibraryScanner
{
    private static readonly Dictionary<string, ImageSource?> ThumbCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static ScanResult Scan(EngineInfo engine)
    {
        var result = new ScanResult();
        if (!engine.IsValid)
        {
            result.Error = "没找到 Wallpaper Engine 安装目录";
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) 创意工坊：<lib>\steamapps\workshop\content\431960\<id>\project.json
        foreach (var root in engine.LibraryRoots)
        {
            result.Roots.Add(root);
            foreach (var dir in SafeDirs(root))
            {
                var pj = Path.Combine(dir, "project.json");
                if (!File.Exists(pj)) continue;
                var item = Parse(pj, dir, "创意工坊", Path.GetFileName(dir));
                if (item is not null && seen.Add(item.Folder)) result.Items.Add(item);
            }
        }

        // 2) 本地项目：<engine>\projects\myprojects\<name>\project.json
        var myProjects = Path.Combine(engine.EngineDir, "projects", "myprojects");
        if (Directory.Exists(myProjects))
        {
            result.Roots.Add(myProjects);
            foreach (var dir in SafeDirs(myProjects))
            {
                var pj = Path.Combine(dir, "project.json");
                if (!File.Exists(pj)) continue;
                var item = Parse(pj, dir, "本地项目", Path.GetFileName(dir));
                if (item is not null && seen.Add(item.Folder)) result.Items.Add(item);
            }
        }

        // 3) 工程目录里直接放的项目（wallpaper_engine\projects\*.json 少见，忽略）
        result.Items.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCulture));

        if (result.Items.Count == 0 && result.Error is null)
            result.Error = "目录找到了，但里面没有已安装壁纸";

        return result;
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch { return Array.Empty<string>(); }
    }

    private static WallpaperItem? Parse(string projectJsonPath, string folder, string source, string fallbackId)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(projectJsonPath));
            var root = doc.RootElement;

            string Str(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? ""
                    : "";

            var title = Str("title");
            if (string.IsNullOrWhiteSpace(title)) title = fallbackId;

            var type = Str("type").ToLowerInvariant();
            if (type.Length == 0) type = "scene";

            var mediaRel = Str("file");
            var mediaAbs = mediaRel.Length > 0 ? Path.Combine(folder, mediaRel.Replace('/', '\\')) : null;

            var tags = new List<string>();
            if (root.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array)
                foreach (var e in t.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String) tags.Add(e.GetString() ?? "");

            var accent = "#242A33";
            if (root.TryGetProperty("general", out var gen) &&
                gen.TryGetProperty("properties", out var props) &&
                props.TryGetProperty("schemecolor", out var sc) &&
                sc.TryGetProperty("value", out var scv) &&
                scv.ValueKind == JsonValueKind.String)
            {
                accent = SchemeToHex(scv.GetString());
            }

            var previewRel = Str("preview");
            string? previewAbs = null;
            if (previewRel.Length > 0)
            {
                var candidate = Path.Combine(folder, previewRel.Replace('/', '\\'));
                if (File.Exists(candidate)) previewAbs = candidate;
            }
            if (previewAbs is null) previewAbs = FindAnyPreview(folder);

            return new WallpaperItem
            {
                Id = Path.GetFileName(folder),
                WorkshopId = Str("workshopid") is { Length: > 0 } wid ? wid : "",
                Title = title,
                TypeKey = type,
                Folder = folder,
                LaunchPath = projectJsonPath,
                MediaPath = mediaAbs,
                PreviewPath = previewAbs,
                AccentHex = accent,
                Tags = string.Join(" · ", tags),
                Source = source,
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? FindAnyPreview(string folder)
    {
        foreach (var name in new[] { "preview.gif", "preview.jpg", "preview.png", "preview.jpeg", "preview.webp" })
        {
            var p = Path.Combine(folder, name);
            if (File.Exists(p)) return p;
        }
        try
        {
            var hit = Directory.GetFiles(folder, "preview.*").FirstOrDefault();
            if (hit is not null) return hit;
        }
        catch { /* ignore */ }
        return null;
    }

    private static string SchemeToHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "#242A33";
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return "#242A33";
        double[] c = new double[3];
        for (int i = 0; i < 3; i++)
        {
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out c[i])) return "#242A33";
        }
        byte R = (byte)Math.Clamp((int)(c[0] * 255), 0, 255);
        byte G = (byte)Math.Clamp((int)(c[1] * 255), 0, 255);
        byte B = (byte)Math.Clamp((int)(c[2] * 255), 0, 255);
        return $"#{R:X2}{G:X2}{B:X2}";
    }

    /// <summary>解码预览图（GIF 会合成出完整的一帧），带缓存。</summary>
    public static ImageSource? LoadThumbnail(string? path, int decodeWidth = 460)
    {
        if (string.IsNullOrEmpty(path)) return null;
        lock (ThumbCache)
        {
            if (ThumbCache.TryGetValue(path, out var cached)) return cached;
        }

        ImageSource? bmp = null;
        try
        {
            if (Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            {
                bmp = GifThumbnailer.Load(path, decodeWidth);
            }

            if (bmp is null)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.DecodePixelWidth = decodeWidth;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                bmp = image;
            }
        }
        catch
        {
            bmp = null;
        }

        lock (ThumbCache) ThumbCache[path] = bmp;
        return bmp;
    }
}
