using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopPaper.Models;
using DesktopPaper.Services;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DesktopPaper;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private EngineInfo? _engineInfo;
    private EngineController? _engine;
    private RotationService? _rotation;

    private readonly ObservableCollection<WallpaperItem> _all = new();
    private readonly ObservableCollection<WallpaperItem> _view = new();

    private readonly DispatcherTimer _tickTimer = new();
    private readonly DispatcherTimer _saveTimer = new();
    private readonly DispatcherTimer _toastTimer = new();

    private Forms.NotifyIcon? _tray;
    private bool _loading = true;
    private bool _exiting;
    private bool _bulk;
    private bool _trayTipShown;
    private string _filterKind = "all";

    private const string AutoRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoRunName = "DesktopPaper";

    private static readonly SolidColorBrush StatusRunningBrush = Frozen(0x3D, 0xDC, 0x97);
    private static readonly SolidColorBrush StatusPausedBrush = Frozen(0xF5, 0xA5, 0x24);
    private static readonly SolidColorBrush StatusOffBrush = Frozen(0x6B, 0x76, 0x88);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsStore.Load();
        Gallery.ItemsSource = _view;

        _tickTimer.Interval = TimeSpan.FromSeconds(1);
        _tickTimer.Tick += (_, _) => OnTick();

        _saveTimer.Interval = TimeSpan.FromMilliseconds(900);
        _saveTimer.Tick += (_, _) => FlushSave();

        _toastTimer.Interval = TimeSpan.FromSeconds(4);
        _toastTimer.Tick += (_, _) => HideToast();

        ApplySettingsToUi();

        // 高 DPI 下别让窗口高出屏幕
        var work = SystemParameters.WorkArea;
        if (Width > work.Width - 40) Width = Math.Max(MinWidth, work.Width - 40);
        if (Height > work.Height - 32) Height = Math.Max(MinHeight, work.Height - 32);

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    // ===================== 启动 =====================

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        DarkTitleBar.Apply(this);
        BuildTrayIcon();
        LoadLibrary();
        _tickTimer.Start();
    }

    private void LoadLibrary()
    {
        _loading = true;
        foreach (var item in _all) item.PropertyChanged -= Item_PropertyChanged;
        _all.Clear();
        _view.Clear();

        _engineInfo = EngineLocator.Locate(_settings.EngineDirectory);
        if (_engineInfo is null || !_engineInfo.IsValid)
        {
            _engine = null;
            _rotation = null;
            StatLine1.Text = "没找到 Wallpaper Engine";
            StatLine2.Text = "请确认已经通过 Steam 安装并运行过一次";
            NowText.Text = "当前壁纸：未知";
            NextText.Text = "";
            CountBadge.Text = "—";
            EmptyHint.Text = "找不到 Wallpaper Engine 的安装目录。\n如果装在别的盘，点左下角「手动指定 Wallpaper Engine 目录」。";
            EmptyHint.Visibility = Visibility.Visible;
            PickEngineButton.Visibility = Visibility.Visible;
            _loading = false;
            return;
        }

        PickEngineButton.Visibility = Visibility.Collapsed;
        _engine = new EngineController(_engineInfo);

        _rotation = new RotationService(_engine, _settings)
        {
            Resolver = id => _all.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)),
        };
        _rotation.Failed += msg => Dispatcher.BeginInvoke(new Action(() =>
        {
            DebugLog.Write("切换失败：" + msg);
            ShowToast("切换失败：" + msg);
        }));
        _rotation.CurrentChanged += item => Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateCurrentFlags(item);
            UpdateStatus();
            ScheduleSave();
        }));
        _rotation.StateChanged += () => Dispatcher.BeginInvoke(new Action(UpdateStatus));

        var scan = LibraryScanner.Scan(_engineInfo);
        foreach (var item in scan.Items)
        {
            if (_settings.Stats.TryGetValue(item.Id, out var stat))
            {
                item.PlayCount = stat.Count;
                item.LastShown = stat.LastShown;
            }
            item.IsSelected = _settings.SelectedIds.Count == 0 || _settings.SelectedIds.Contains(item.Id);
            item.PropertyChanged += Item_PropertyChanged;
            _all.Add(item);
        }

        LibraryHint.Text = scan.Roots.Count == 0
            ? ""
            : string.Join("   ·   ", scan.Roots.Select(ShortenPath));

        if (scan.Error is not null && _all.Count == 0)
        {
            EmptyHint.Text = scan.Error;
            EmptyHint.Visibility = Visibility.Visible;
        }

        DebugLog.Write($"启动：壁纸 {_all.Count} 张，模式 {_settings.Mode}，引擎 {_engineInfo.EngineDir}");
        _rotation.SetPool(_all.Where(x => x.IsSelected), syncCurrent: true);
        UpdateCurrentFlags(_rotation.Current);
        ApplyFilters();
        UpdateStatus();
        StartThumbnailLoad();
        _loading = false;
    }

    private void StartThumbnailLoad()
    {
        var snapshot = _all.ToList();
        Task.Run(() =>
        {
            foreach (var item in snapshot)
            {
                var thumb = LibraryScanner.LoadThumbnail(item.PreviewPath, 460);
                if (thumb is null) continue;
                Dispatcher.BeginInvoke(new Action(() => item.Thumbnail = thumb));
            }
        });
    }

    // ===================== 图库与筛选 =====================

    private void ApplyFilters()
    {
        var query = (SearchBox.Text ?? "").Trim();
        _view.Clear();
        foreach (var item in _all)
        {
            bool ok = _filterKind switch
            {
                "scene" => item.TypeKey == "scene",
                "video" => item.TypeKey == "video",
                "web" => item.TypeKey is "web" or "application",
                "stale" => item.PlayCount == 0,
                _ => true,
            };
            if (ok && query.Length > 0)
            {
                ok = item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || item.Tags.Contains(query, StringComparison.OrdinalIgnoreCase);
            }
            if (ok) _view.Add(item);
        }

        CountBadge.Text = _all.Count == 0 ? "—" : $"{_view.Count} / {_all.Count}";
        if (_view.Count == 0 && _all.Count > 0)
        {
            EmptyHint.Text = "这里没有符合条件的壁纸，换个筛选条件试试。";
            EmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyHint.Visibility = Visibility.Collapsed;
        }
        UpdateStats();
    }

    private void UpdateStats()
    {
        if (_all.Count == 0) return;
        int selected = _all.Count(x => x.IsSelected);
        int never = _all.Count(x => x.PlayCount == 0);
        StatLine1.Text = $"库里 {_all.Count} 张 · 参与轮换 {selected} 张";
        StatLine2.Text = never > 0
            ? $"还有 {never} 张从没上过桌"
            : "每一张都轮到过了";
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint is not null)
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (!_loading) ApplyFilters();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _filterKind = FilterScene.IsChecked == true ? "scene"
            : FilterVideo.IsChecked == true ? "video"
            : FilterWeb.IsChecked == true ? "web"
            : FilterStale.IsChecked == true ? "stale"
            : "all";
        ApplyFilters();
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WallpaperItem.IsSelected) || _bulk || _loading) return;
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        _settings.SelectedIds = _all.Where(i => i.IsSelected).Select(i => i.Id).ToList();
        _rotation?.SetPool(_all.Where(i => i.IsSelected));
        UpdateStats();
        ScheduleSave();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        _bulk = true;
        foreach (var item in _view) item.IsSelected = true;
        _bulk = false;
        OnSelectionChanged();
    }

    private void Invert_Click(object sender, RoutedEventArgs e)
    {
        _bulk = true;
        foreach (var item in _view) item.IsSelected = !item.IsSelected;
        _bulk = false;
        OnSelectionChanged();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _bulk = true;
        foreach (var item in _view) item.IsSelected = false;
        _bulk = false;
        OnSelectionChanged();
    }

    // ===================== 卡片操作 =====================

    private void Card_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not WallpaperItem item) return;

        if (e.ClickCount >= 2)
        {
            if (!item.IsSelected) item.IsSelected = true;
            ApplyNow(item);
            e.Handled = true;
            return;
        }

        item.IsSelected = !item.IsSelected;
        e.Handled = true;
    }

    private async void ApplyNow(WallpaperItem item)
    {
        if (_engine is null)
        {
            ShowToast("还没有连接上 Wallpaper Engine");
            return;
        }

        ShowToast($"正在换成「{item.Title}」…");
        var monitor = _settings.MonitorIndex;
        var result = await Task.Run(() => _engine.Apply(item, monitor));

        if (result.Ok)
        {
            _rotation?.MarkShown(item);
            DebugLog.Write($"手动切换到：{item.Title} ({item.Id})");
            UpdateCurrentFlags(item);
            ShowToast($"已换成「{item.Title}」");
            FlushSave();
        }
        else
        {
            ShowToast("切换失败：" + result.Message);
        }
        UpdateStatus();
    }

    private async void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (_rotation is null)
        {
            ShowToast("还没有连接上 Wallpaper Engine");
            return;
        }
        SkipButton.IsEnabled = false;
        var ok = await Task.Run(() => _rotation.Advance(true));
        SkipButton.IsEnabled = true;
        if (!ok && _rotation.LastError is { } err) ShowToast(err);
        UpdateStatus();
    }

    // ===================== 设置项 =====================

    private void ApplySettingsToUi()
    {
        _loading = true;

        ModeInterval.IsChecked = _settings.Mode == RotationMode.Interval;
        ModeClock.IsChecked = _settings.Mode == RotationMode.Clock;
        ModeOff.IsChecked = _settings.Mode == RotationMode.Off;
        IntervalPanel.Visibility = _settings.Mode == RotationMode.Interval ? Visibility.Visible : Visibility.Collapsed;
        ClockPanel.Visibility = _settings.Mode == RotationMode.Clock ? Visibility.Visible : Visibility.Collapsed;

        int minutes = Math.Clamp(_settings.IntervalMinutes, 1, 60 * 24 * 7);
        if (minutes >= 60 && minutes % 60 == 0)
        {
            UnitHour.IsChecked = true;
            IntervalBox.Text = (minutes / 60).ToString();
        }
        else
        {
            UnitMin.IsChecked = true;
            IntervalBox.Text = minutes.ToString();
        }

        ClockBox.Text = string.Join(", ", _settings.ClockTimes);

        OrderShuffle.IsChecked = _settings.Order == OrderMode.Shuffle;
        OrderSeq.IsChecked = _settings.Order == OrderMode.Sequential;
        PreferStale.IsChecked = _settings.PreferStale;
        CloseToTray.IsChecked = _settings.CloseToTray;
        AutoStart.IsChecked = IsAutoStartEnabled();
        _settings.StartWithWindows = AutoStart.IsChecked == true;

        BuildMonitorChips();

        _loading = false;
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Mode = ModeInterval.IsChecked == true ? RotationMode.Interval
            : ModeClock.IsChecked == true ? RotationMode.Clock
            : RotationMode.Off;

        IntervalPanel.Visibility = _settings.Mode == RotationMode.Interval ? Visibility.Visible : Visibility.Collapsed;
        ClockPanel.Visibility = _settings.Mode == RotationMode.Clock ? Visibility.Visible : Visibility.Collapsed;

        _rotation?.ResetAnchor();
        UpdateStatus();
        ScheduleSave();
    }

    private void Unit_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyIntervalFromUi();
    }

    private void Interval_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ApplyIntervalFromUi();
    }

    private void ApplyIntervalFromUi()
    {
        if (!int.TryParse((IntervalBox.Text ?? "").Trim(), out var value) || value <= 0)
            return;
        var minutes = UnitHour.IsChecked == true ? value * 60 : value;
        minutes = Math.Clamp(minutes, 1, 60 * 24 * 7);
        if (minutes == _settings.IntervalMinutes) return;
        _settings.IntervalMinutes = minutes;
        _rotation?.Recalc();
        UpdateStatus();
        ScheduleSave();
    }

    private void Clock_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var parts = (ClockBox.Text ?? "")
            .Split(new[] { ',', '，', ';', '；', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        if (parts.Count == 0) return;
        var valid = RotationService.ParseTimes(parts);
        if (valid.Count == 0) return;
        _settings.ClockTimes = valid.Select(t => t.ToString(@"hh\:mm")).ToList();
        _rotation?.ResetAnchor();
        UpdateStatus();
        ScheduleSave();
    }

    private void Order_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Order = OrderShuffle.IsChecked == true ? OrderMode.Shuffle : OrderMode.Sequential;
        _rotation?.Recycle();
        ScheduleSave();
    }

    private void PreferStale_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.PreferStale = PreferStale.IsChecked == true;
        _rotation?.Recycle();
        ScheduleSave();
    }

    private void CloseToTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.CloseToTray = CloseToTray.IsChecked == true;
        ScheduleSave();
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AutoStart.IsChecked == true;
        SetAutoStart(on);
        _settings.StartWithWindows = on;
        ScheduleSave();
    }

    private void BuildMonitorChips()
    {
        MonitorPanel.Children.Clear();
        var screens = Forms.Screen.AllScreens;
        int current = Math.Clamp(_settings.MonitorIndex, 0, Math.Max(0, screens.Length - 1));
        for (int i = 0; i < screens.Length; i++)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("ChipToggle"),
                GroupName = "monitor",
                Content = screens[i].Primary ? $"显示器 {i + 1} · 主" : $"显示器 {i + 1}",
                Tag = i,
                IsChecked = i == current,
            };
            rb.Checked += Monitor_Checked;
            MonitorPanel.Children.Add(rb);
        }
    }

    private void Monitor_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb || rb.Tag is not int index) return;
        _settings.MonitorIndex = index;
        _rotation?.SyncCurrentFromEngine();
        _rotation?.ResetAnchor();
        UpdateStatus();
        ScheduleSave();
    }

    // ===================== 状态刷新 =====================

    private void OnTick()
    {
        _rotation?.Update();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var current = _rotation?.Current;
        NowText.Text = current is null
            ? "当前壁纸：未知"
            : $"正在显示：{Truncate(current.Title, 44)}";

        NextText.Text = _rotation?.DescribeNextSwitch() ?? "";

        if (_settings.Mode == RotationMode.Off)
        {
            StatusDot.Fill = StatusOffBrush;
            PauseButton.Content = "已关闭";
        }
        else if (_rotation?.Paused == true)
        {
            StatusDot.Fill = StatusPausedBrush;
            PauseButton.Content = "继续";
        }
        else
        {
            StatusDot.Fill = StatusRunningBrush;
            PauseButton.Content = "暂停";
        }
    }

    private void UpdateCurrentFlags(WallpaperItem? current)
    {
        foreach (var item in _all)
            item.IsCurrent = current is not null && item.Id.Equals(current.Id, StringComparison.OrdinalIgnoreCase);
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_rotation is null) return;
        if (_settings.Mode == RotationMode.Off)
        {
            ShowToast("轮播已关闭，先在左侧选一种轮播方式");
            return;
        }
        _rotation.SetPaused(!_rotation.Paused);
        UpdateStatus();
    }

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        LoadLibrary();
        _loading = false;
        ShowToast($"扫描完成，共 {_all.Count} 张壁纸");
    }

    private void PickEngine_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择 Wallpaper Engine 的安装目录（里面有 wallpaper64.exe 和 config.json）",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;

        var info = EngineLocator.FromEngineDir(dialog.SelectedPath);
        if (info is null)
        {
            MessageBox.Show("这个目录里没有 wallpaper64.exe 和 config.json，换个目录试试。",
                "DesktopPaper", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _settings.EngineDirectory = dialog.SelectedPath;
        FlushSave();
        _loading = true;
        LoadLibrary();
        _loading = false;
    }

    // ===================== 托盘与退出 =====================

    private void BuildTrayIcon()
    {
        System.Drawing.Icon? icon = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
        }
        catch { /* ignore */ }

        icon ??= System.Drawing.SystemIcons.Application;

        try
        {
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        catch { /* ignore */ }

        _tray = new Forms.NotifyIcon
        {
            Icon = icon,
            Visible = true,
            Text = "DesktopPaper · 壁纸轮播",
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开面板", null, (_, _) => RestoreFromTray());
        menu.Items.Add("立即换一张", null, async (_, _) =>
        {
            if (_rotation is null) return;
            await Task.Run(() => _rotation.Advance(true));
            _ = Dispatcher.BeginInvoke(new Action(UpdateStatus));
        });
        menu.Items.Add("暂停 / 继续", null, (_, _) =>
        {
            if (_rotation is null) return;
            _rotation.SetPaused(!_rotation.Paused);
            UpdateStatus();
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());

        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (_settings.CloseToTray && _tray is not null)
        {
            e.Cancel = true;
            Hide();
            if (!_trayTipShown)
            {
                _trayTipShown = true;
                try
                {
                    _tray.ShowBalloonTip(2500, "DesktopPaper", "已经缩到托盘，轮播继续在后台跑。", Forms.ToolTipIcon.Info);
                }
                catch { /* ignore */ }
            }
            return;
        }
        ExitApp();
    }

    private void ExitApp()
    {
        _exiting = true;
        FlushSave();
        _tickTimer.Stop();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        Application.Current.Shutdown();
    }

    // ===================== 杂项 =====================

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushSave()
    {
        _saveTimer.Stop();
        SettingsStore.Save(_settings);
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    private static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutoRunKey);
            return key?.GetValue(AutoRunName) is string s && s.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutoRunKey, writable: true);
            if (key is null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) key.SetValue(AutoRunName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(AutoRunName, throwOnMissingValue: false);
            }
        }
        catch { /* ignore */ }
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";

    private static string ShortenPath(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 3 ? path : "…\\" + string.Join("\\", parts.Skip(parts.Length - 3));
    }
}
