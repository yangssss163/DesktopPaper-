namespace DesktopPaper.Models;

public enum RotationMode
{
    Off,
    Interval,
    Clock,
}

public enum OrderMode
{
    Shuffle,
    Sequential,
}

public sealed class WallpaperStat
{
    public int Count { get; set; }
    public DateTime? LastShown { get; set; }
}

public sealed class AppSettings
{
    public RotationMode Mode { get; set; } = RotationMode.Interval;

    /// <summary>轮换间隔（分钟）。</summary>
    public int IntervalMinutes { get; set; } = 30;

    /// <summary>按时刻轮换的时间点，格式 HH:mm。</summary>
    public List<string> ClockTimes { get; set; } = new() { "08:00", "12:00", "19:00" };

    public OrderMode Order { get; set; } = OrderMode.Shuffle;

    /// <summary>优先轮换最久没看过的壁纸。</summary>
    public bool PreferStale { get; set; } = true;

    /// <summary>参与轮换的壁纸 Id；为空表示全部参与。</summary>
    public List<string> SelectedIds { get; set; } = new();

    /// <summary>目标显示器序号。</summary>
    public int MonitorIndex { get; set; }

    public bool StartWithWindows { get; set; }

    public bool CloseToTray { get; set; } = true;

    /// <summary>用户手动指定的 Wallpaper Engine 目录（自动检测失败时使用）。</summary>
    public string? EngineDirectory { get; set; }

    public Dictionary<string, WallpaperStat> Stats { get; set; } = new();
}
