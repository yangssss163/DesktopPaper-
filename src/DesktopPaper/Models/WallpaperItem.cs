using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace DesktopPaper.Models;

/// <summary>一张已安装的壁纸（来自创意工坊或本地项目）。</summary>
public sealed class WallpaperItem : INotifyPropertyChanged
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string TypeKey { get; init; } = "other";
    public string Folder { get; init; } = "";
    public string LaunchPath { get; init; } = "";
    /// <summary>项目内的媒体文件（.mp4 / .html / scene.json），作为备用启动路径。</summary>
    public string? MediaPath { get; init; }
    public string? PreviewPath { get; init; }
    public string AccentHex { get; init; } = "#242A33";
    public string Tags { get; init; } = "";
    public string Source { get; init; } = "";
    public string WorkshopId { get; init; } = "";

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    private ImageSource? _thumbnail;
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set => Set(ref _thumbnail, value);
    }

    private bool _isCurrent;
    /// <summary>是否正显示在桌面上。</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set => Set(ref _isCurrent, value);
    }

    public string TypeLabel => TypeKey switch
    {
        "scene" => "场景",
        "video" => "视频",
        "web" => "网页",
        "application" => "应用",
        _ => "其他",
    };

    private int _playCount;
    public int PlayCount
    {
        get => _playCount;
        set
        {
            if (Set(ref _playCount, value)) OnPropertyChanged(nameof(SubText));
        }
    }

    private DateTime? _lastShown;
    public DateTime? LastShown
    {
        get => _lastShown;
        set
        {
            if (Set(ref _lastShown, value)) OnPropertyChanged(nameof(SubText));
        }
    }

    public string SubText
    {
        get
        {
            if (LastShown is null || PlayCount == 0) return "从未展示 · 吃灰中";
            var span = DateTime.Now - LastShown.Value;
            string when = span.TotalMinutes < 1 ? "刚刚"
                : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} 分钟前"
                : span.TotalDays < 1 ? $"{(int)span.TotalHours} 小时前"
                : span.TotalDays < 30 ? $"{(int)span.TotalDays} 天前"
                : "很久以前";
            return $"{when} · 看过 {PlayCount} 次";
        }
    }

    public void RefreshSubText() => OnPropertyChanged(nameof(SubText));

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
