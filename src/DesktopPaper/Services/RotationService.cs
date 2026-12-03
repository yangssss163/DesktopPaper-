using System.Globalization;
using DesktopPaper.Models;

namespace DesktopPaper.Services;

/// <summary>轮换调度：按间隔 / 按时刻，洗牌式不重复播放。</summary>
public sealed class RotationService
{
    private readonly EngineController _engine;
    private readonly AppSettings _settings;

    private List<WallpaperItem> _pool = new();
    private readonly Queue<WallpaperItem> _queue = new();
    private DateTime _anchor = DateTime.Now;
    private DateTime? _clockTarget;
    private bool _cycleDirty = true;

    public RotationService(EngineController engine, AppSettings settings)
    {
        _engine = engine;
        _settings = settings;
    }

    public WallpaperItem? Current { get; private set; }
    public DateTime? NextSwitch { get; private set; }
    public bool Paused { get; private set; }
    public string? LastError { get; private set; }
    public int PoolCount => _pool.Count;
    public int CycleRemaining => _queue.Count;
    public bool Busy { get; private set; }

    public event Action? StateChanged;
    public event Action<WallpaperItem?>? CurrentChanged;
    public event Action<string>? Failed;

    /// <summary>按 Id 在全库中查找壁纸（当前壁纸可能不在轮换池里）。</summary>
    public Func<string, WallpaperItem?>? Resolver { get; set; }

    public void SetPool(IEnumerable<WallpaperItem> items, bool syncCurrent = false)
    {
        _pool = items.ToList();
        _queue.Clear();
        _cycleDirty = true;
        if (syncCurrent || Current is null) SyncCurrentFromEngine();
        Recalc();
    }

    /// <summary>从 Wallpaper Engine 配置里读出当前壁纸，作为起点。</summary>
    public void SyncCurrentFromEngine()
    {
        var id = _engine.CurrentFolderId(_settings.MonitorIndex);
        if (id is null) return;
        if (Current?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true) return;

        Current = _pool.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                  ?? Resolver?.Invoke(id);
        _cycleDirty = true;
        CurrentChanged?.Invoke(Current);
    }

    public void ResetAnchor()
    {
        _anchor = DateTime.Now;
        _clockTarget = null;
        Recalc();
    }

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (paused) NextSwitch = null;
        else { _anchor = DateTime.Now; _clockTarget = null; }
        Recalc();
    }

    /// <summary>每秒调用：到点就换。</summary>
    public void Update()
    {
        if (Paused || _settings.Mode == RotationMode.Off)
        {
            if (NextSwitch is not null)
            {
                NextSwitch = null;
                StateChanged?.Invoke();
            }
            return;
        }

        var now = DateTime.Now;
        var interval = TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes));

        if (_settings.Mode == RotationMode.Interval)
        {
            var due = _anchor + interval;
            if (now >= due)
            {
                Advance();
                return;
            }
            if (NextSwitch != due)
            {
                NextSwitch = due;
                StateChanged?.Invoke();
            }
            return;
        }

        // 按时刻
        _clockTarget ??= NextClockAfter(_anchor);
        if (now >= _clockTarget.Value)
        {
            Advance();
            return;
        }
        if (NextSwitch != _clockTarget)
        {
            NextSwitch = _clockTarget;
            StateChanged?.Invoke();
        }
    }

    /// <summary>池子/顺序变了：重排下一轮，但不重置计时。</summary>
    public void Recycle()
    {
        _queue.Clear();
        _cycleDirty = true;
        StateChanged?.Invoke();
    }

    public void Recalc()
    {
        _cycleDirty = true;
        if (Paused || _settings.Mode == RotationMode.Off) NextSwitch = null;
        else if (_settings.Mode == RotationMode.Interval)
            NextSwitch = _anchor + TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes));
        else
        {
            _clockTarget = NextClockAfter(DateTime.Now > _anchor ? DateTime.Now : _anchor);
            NextSwitch = _clockTarget;
        }
        StateChanged?.Invoke();
    }

    public bool Advance(bool manual = false)
    {
        if (Busy) return false;
        if (_pool.Count == 0)
        {
            LastError = "轮换池是空的，先勾选几张壁纸";
            Failed?.Invoke(LastError);
            return false;
        }

        var item = PickNext();
        if (item is null) return false;

        Busy = true;
        try
        {
            var result = _engine.Apply(item, _settings.MonitorIndex);
            if (!result.Ok)
            {
                LastError = result.Message;
                Failed?.Invoke(result.Message);
                return false;
            }

            Current = item;
            LastError = null;
            MarkShown(item);
            DebugLog.Write($"轮换到：{item.Title} ({item.Id})");

            _anchor = DateTime.Now;
            _clockTarget = null;
            if (_settings.Mode == RotationMode.Off || Paused) NextSwitch = null;
            else if (_settings.Mode == RotationMode.Interval)
                NextSwitch = _anchor + TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes));
            else
                NextSwitch = NextClockAfter(_anchor);

            CurrentChanged?.Invoke(item);
            StateChanged?.Invoke();
            return true;
        }
        finally
        {
            Busy = false;
        }
    }

    public void MarkShown(WallpaperItem item)
    {
        if (!_settings.Stats.TryGetValue(item.Id, out var stat))
        {
            stat = new WallpaperStat();
            _settings.Stats[item.Id] = stat;
        }
        stat.Count++;
        stat.LastShown = DateTime.Now;
        item.PlayCount = stat.Count;
        item.LastShown = stat.LastShown;
    }

    private WallpaperItem? PickNext()
    {
        if (_cycleDirty || _queue.Count == 0) BuildCycle();
        if (_queue.Count == 0) return null;
        var item = _queue.Dequeue();
        if (_pool.Count > 1 && Current is not null && item.Id == Current.Id && _queue.Count > 0)
            item = _queue.Dequeue();
        return item;
    }

    private void BuildCycle()
    {
        var list = new List<WallpaperItem>(_pool);

        if (_settings.PreferStale)
        {
            // 最久未看（从未看过的排最前）
            list.Sort((a, b) =>
            {
                var x = a.LastShown ?? DateTime.MinValue;
                var y = b.LastShown ?? DateTime.MinValue;
                return x.CompareTo(y);
            });
        }

        if (_settings.Order == OrderMode.Shuffle)
        {
            if (_settings.PreferStale)
            {
                // 保持"老的先上"，但相邻三张内部随机，避免顺序太死板
                for (int i = 0; i < list.Count; i += 3)
                {
                    int end = Math.Min(i + 3, list.Count);
                    for (int j = end - 1; j > i; j--)
                    {
                        int k = Random.Shared.Next(i, j + 1);
                        (list[j], list[k]) = (list[k], list[j]);
                    }
                }
            }
            else
            {
                for (int i = list.Count - 1; i > 0; i--)
                {
                    int k = Random.Shared.Next(i + 1);
                    (list[i], list[k]) = (list[k], list[i]);
                }
            }
        }

        // 别让这一轮的开头又是桌上那张
        if (list.Count > 1 && Current is not null)
        {
            int idx = list.FindIndex(x => x.Id == Current.Id);
            if (idx == 0)
            {
                var first = list[0];
                list.RemoveAt(0);
                list.Insert(Random.Shared.Next(1, list.Count + 1), first);
            }
        }

        _queue.Clear();
        foreach (var item in list) _queue.Enqueue(item);
        _cycleDirty = false;
    }

    public static List<TimeSpan> ParseTimes(IEnumerable<string> raw)
    {
        var list = new List<TimeSpan>();
        foreach (var s in raw)
        {
            if (TimeSpan.TryParseExact(s.Trim(), new[] { @"h\:mm", @"hh\:mm", @"h\:mm\:ss" },
                    CultureInfo.InvariantCulture, out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
                list.Add(t);
        }
        list.Sort();
        return list;
    }

    private DateTime NextClockAfter(DateTime from)
    {
        var times = ParseTimes(_settings.ClockTimes);
        if (times.Count == 0) return from.AddHours(1);
        for (int d = 0; d < 8; d++)
        {
            foreach (var t in times)
            {
                var cand = from.Date.AddDays(d) + t;
                if (cand > from) return cand;
            }
        }
        return from.AddDays(1);
    }

    public string DescribeNextSwitch()
    {
        if (Paused) return "已暂停";
        if (_settings.Mode == RotationMode.Off) return "轮换已关闭";
        if (NextSwitch is null) return "";
        var span = NextSwitch.Value - DateTime.Now;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        string left = span.TotalHours >= 1
            ? $"{(int)span.TotalHours} 小时 {span.Minutes} 分后"
            : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} 分后" : "马上";
        return $"{NextSwitch.Value:HH:mm} · {left}";
    }
}
