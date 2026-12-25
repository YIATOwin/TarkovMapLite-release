using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Diagnostics;
using System.Text;
using static TarkovMapLite.Chrome;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private readonly DateTime _locationStartup = DateTime.Now;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _shotDelay = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _activity = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTime _raidStartedAt;
    private string _raidMapKey = "", _previewMapKey = "", _watchError = "";
    private PlayerLocator.Fix? _testFix;
    private FileSystemWatcher? _watcher;
    private long _nextPollTick;
    private DateTime? _lastFileEvent, _lastEventPoll, _lastPeriodicPoll;
    private int _pendingEvent;
    private void StartTracking()
    {
        _timer.Tick += (_, _) =>
        {
            _nextPollTick = Environment.TickCount64 + 3000;
            _lastPeriodicPoll = DateTime.Now;
            PollLocation();
        };
        _shotDelay.Tick += (_, _) =>
        {
            _shotDelay.Stop();
            _lastEventPoll = DateTime.Now;
            PollLocation();
        };
        _activity.Tick += (_, _) => { UpdatePollStatus(); PumpMobile(); };
        _player.UseFolder(PlayerLocator.ResolveFolder());
        _nextPollTick = Environment.TickCount64 + 3000;
        _timer.Start(); _activity.Start();
        PollLocation();
    }
    private void StopTracking()
    {
        _timer.Stop(); _activity.Stop(); StopWatcher();
    }
    private void StopWatcher()
    {
        _shotDelay.Stop();
        var previous = _watcher;
        _watcher = null; previous?.Dispose();
    }
    private void EnsureScreenshotWatcher()
    {
        var dir = _player.Folder;
        bool available = Directory.Exists(dir);
        if (available && _watcher != null && string.Equals(_watcher.Path, dir, StringComparison.OrdinalIgnoreCase)) return;
        StopWatcher();
        if (!available) { _watchError = "目录暂不可用"; return; }
        try
        {
            _watcher = new FileSystemWatcher(dir, "*.png") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            _watcher.Created += ScreenshotChanged;
            _watcher.Renamed += ScreenshotChanged;
            _watcher.Changed += ScreenshotChanged;
            _watcher.Error += (sender, e) => Dispatcher.UIThread.Post(() =>
            {
                if (sender != _watcher || _closed) return;
                _watchError = e.GetException().Message;
                StopWatcher(); UpdatePollStatus();
            });
            _watcher.EnableRaisingEvents = true;
            _watchError = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            _watchError = ex.Message;
            StopWatcher();
        }
    }
    private void ScreenshotChanged(object sender, FileSystemEventArgs e)
    {
        if (!e.FullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || Interlocked.Exchange(ref _pendingEvent, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _pendingEvent, 0);
            if (sender != _watcher || _closed) return;
            _lastFileEvent = DateTime.Now;
            if (!_shotDelay.IsEnabled) _shotDelay.Start();
            UpdatePollStatus();
        });
    }
    private void UpdatePollStatus()
    {
        var seconds = (Math.Max(0, _nextPollTick - Environment.TickCount64) + 999) / 1000;
        var label = _watcher == null ? "仅轮询" : "监听中 · 轮询";
        _state.Poll = !_timer.IsEnabled ? "轮询已停" : _shotDelay.IsEnabled ? "检测新截图…" : seconds == 0 ? "正在轮询…" : $"{label} {seconds}s";
        _pollText.Foreground = _watcher == null ? Sand : Green;
    }
    private void OnNewScreenshot()
    {
        _testFix = null;
        _previewMapKey = _player.Current != null && _raidMapKey.Length == 0 ? CurrentMap?.Key ?? "" : "";
        UpdatePlayerMarker();
        // Follow a confirmed ship fix once. Polling and manual deck browsing must not fight each other.
        if (CurrentMap is { BaseLayer: not null } ship && ship.Data == _raidMapKey && _canvas.PlayerFloor is { } deck)
            _canvas.ShowFloor(deck);
        UpdateLocationStatus();
    }

    private void BeginRaid(string key, DateTime? loggedAt)
    {
        // 日志缺少时间或时间超前时，以前一次扫描为界。用本次读取时刻会漏掉刚落盘的截图。
        var reliable = loggedAt is { } timestamp && timestamp <= DateTime.Now;
        var started = reliable ? loggedAt.GetValueOrDefault() : _player.LastPollAt;
        if (started < _locationStartup) started = _locationStartup;
        if (reliable && key.Length > 0) CleanupRaidScreenshots(_raidStartedAt, started);
        _raidStartedAt = reliable && key.Length > 0 ? started : DateTime.MinValue;
        _raidMapKey = key;
        _player.NotBefore = started; _testFix = null; _previewMapKey = "";
        _pinnedExit = null;
        _canvas.PlayerPosition = null; _canvas.PlayerForward = null; _canvas.PlayerMapKey = ""; _canvas.PlayerFloor = null;
        if (key.Length > 0) SelectMap(key);
    }
    private void PollLocation()
    {
        _log.Poll();
        // 启动后才发现日志时，回放不会发进图事件；新游戏会话也不能沿用旧绑定。
        if (_raidMapKey != _log.LastSceneMapKey)
        {
            if (_log.LastSceneMapKey.Length == 0) BeginRaid("", null);
            else if (_log.LastSceneAt is { } started && started > _player.NotBefore && started <= DateTime.Now)
                BeginRaid(_log.LastSceneMapKey, started);
            else
            {
                _raidMapKey = _log.LastSceneMapKey;
                _previewMapKey = "";
                UpdatePlayerMarker();
            }
        }
        EnsureScreenshotWatcher();
        _player.Poll();
        UpdateLocationStatus();
        UpdatePollStatus();
    }

    private void UpdatePlayerMarker()
    {
        // Explicit manual preview wins until the next newly detected live screenshot.
        if (_testFix is { } test && CurrentMap is { } viewing)
        {
            ApplyFix(viewing, test.X, test.Y, test.Z, test.ForwardX, test.ForwardZ);
            return;
        }
        // 1) 真实定位：只认"本次启动之后"的截图（避免把几天前的老图当成当前位置）
        var real = _player.Current;
        var realMap = MapPack.Find(_raidMapKey.Length > 0 ? _raidMapKey : _previewMapKey);
        if (real != null && realMap != null)
        {
            // 对局绑定逻辑地图；同一地图的 SVG/瓦片版必须用当前版本的标定和 key。
            // 查看不相关地图时仍保留原局 key，让画布继续隐藏该位置。
            var projection = CurrentMap is { } viewingMap &&
                string.Equals(viewingMap.Data, realMap.Data, StringComparison.OrdinalIgnoreCase)
                ? viewingMap : realMap;
            ApplyFix(projection, real.X, real.Y, real.Z, real.ForwardX, real.ForwardZ);
            return;
        }
        _canvas.PlayerPosition = null;
        _canvas.PlayerForward = null;
        _canvas.PlayerMapKey = "";
        _canvas.PlayerFloor = null;
    }

    /// <summary>把世界坐标投影到指定地图并交给画布（真实定位和测试截图共用）。</summary>
    private void ApplyFix(MapProjection map, double worldX, double worldY, double worldZ,
        double forwardX, double forwardZ)
    {
        var (x, y) = MapPack.ToImage(map, worldX, worldZ);
        var (fx, fy) = MapPack.ToImage(map, worldX + forwardX * 3, worldZ + forwardZ * 3);
        _canvas.PlayerPosition = new PointF((float)x, (float)y);
        _canvas.PlayerForward = new PointF((float)(fx - x), (float)(fy - y));
        _canvas.PlayerMapKey = map.Key;
        _canvas.PlayerFloor = TarkovData.FloorOfHeight(map.Data, worldX, worldZ, worldY);
        _canvas.InvalidateVisual();
    }


    private void GoToPlayer()
    {
        if (_canvas.PlayerMapKey.Length > 0 && CurrentMap?.Key != _canvas.PlayerMapKey) SelectMap(_canvas.PlayerMapKey, false);
        if (!_canvas.CenterPlayer()) ShowToast("等待定位，请在游戏内截一张图");
    }

    private void UpdateLocationStatus()
    {
        if (Ready) SyncMiniMap();
        var fix = _testFix ?? _player.Current;
        if (fix == null) { _state.Location = _player.Status; return; }
        var map = MapPack.Find(_canvas.PlayerMapKey);
        string mode = _testFix != null ? "测试预览" : _raidMapKey.Length == 0 ? "临时投影 · " + map?.DisplayName : "玩家";
        var floor = map?.DeckLabel(_canvas.PlayerFloor) ?? _canvas.PlayerFloor switch { null => "", -1 => "地下", 0 => "地面", int f => $"{f + 1} 层" };
        if (_player.ReadProblem && _testFix == null) mode = _player.Status + " · 上次位置";
        if (map != null && CurrentMap?.Key != map.Key) mode = $"切回{map.DisplayName}查看位置";
        else if (_canvas.PlayerPosition is { } p && map != null && (p.X < 0 || p.Y < 0 || p.X > map.ViewBoxWidth || p.Y > map.ViewBoxHeight))
            mode += " · 超出地图范围";
        _state.Location = $"{mode}   X {fix.X:0.0}    Z {fix.Z:0.0}    {floor}   ·   {fix.CapturedAt:HH:mm:ss}";
    }

    private void TestNewestScreenshot()
    {
        _testFix = _player.NewestInFolder();
        UpdatePlayerMarker(); UpdateLocationStatus();
        if (_testFix == null) ShowToast(_player.PreviewStatus);
        else ShowToast("按当前地图预览，下一张新截图将恢复自动定位");
    }
    private void CleanupRaidScreenshots(DateTime from, DateTime to)
    {
        if (!PlayerLocator.CleanupShots || from == DateTime.MinValue || to <= from)
        {
            return;
        }
        var folder = _player.Folder.Length > 0 ? _player.Folder : PlayerLocator.ResolveFolder();
        if (!Directory.Exists(folder))
        {
            return;
        }
        // 给截图留 30 秒余量：退出前最后一张可能比进图日志晚一点点写入
        var start = from.AddSeconds(-30);
        var removed = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.png"))
            {
                if (!PlayerLocator.LooksLikeScreenshot(Path.GetFileName(path)))
                {
                    continue;
                }
                var time = File.GetLastWriteTime(path);
                if (time < start || time > to)
                {
                    continue;
                }
                File.Delete(path);
                removed++;
            }
        }
        catch
        {
            // 删不掉就算了，不要影响切图
        }
        if (removed > 0)
        {
            ShowToast($"已清理上一局的截图 {removed} 张（{from:HH:mm}–{to:HH:mm}）");
        }
    }

    internal string LocationDiagnostics()
    {
        var folder = _player.Folder.Length > 0 ? _player.Folder : PlayerLocator.ResolveFolder();
        var text = new StringBuilder();
        text.AppendLine($"TarkovMapLite 截图定位诊断 · {DateTime.Now:O}");
        text.AppendLine($"版本：{AppUpdate.CurrentVersion}　轮询：{_timer.IsEnabled} / {_timer.Interval.TotalMilliseconds}ms");
        text.AppendLine($"目录监听：{(_watcher == null ? "未启用" : "运行中")}　合并延迟：{_shotDelay.Interval.TotalMilliseconds}ms　{_watchError}");
        text.AppendLine($"最近 PNG 通知：{_lastFileEvent:O}\n通知触发检测：{_lastEventPoll:O}\n定时补扫：{_lastPeriodicPoll:O}");
        text.AppendLine($"最后轮询：{_player.LastPollAt:O}\n截图目录：{folder}\n读取下限：{_player.NotBefore:O}");
        text.AppendLine($"读取状态：{_player.Status}\n日志目录：{_log.LogsFolder}\n日志状态：{_log.Status}");
        text.AppendLine($"日志场景：{_log.LastScene}　日志地图：{_log.LastSceneMapKey}　进图时间：{_log.LastSceneAt:O}\n定位绑定地图：{_raidMapKey}　临时投影：{_previewMapKey}　浏览地图：{CurrentMap?.Key}");
        text.AppendLine($"上次有效位置：{_player.Current}\n手动测试：{_player.PreviewStatus}\n测试位置：{_testFix}\n上次自动扫描：\n{_player.ScanReport}");
        text.AppendLine("\n目录内最近 12 个 PNG（仅读取文件名与时间，不读取图像）：");
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.png").Select(p => new FileInfo(p)).OrderByDescending(f => f.LastWriteTimeUtc).Take(12))
                text.AppendLine($"{file.Name}\n  修改：{file.LastWriteTime:O}　创建：{file.CreationTime:O}　字节：{file.Length}　坐标可解析：{PlayerLocator.Parse(file) != null}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text.AppendLine(ex.Message); }
        return text.ToString();
    }

    private Control BuildLocation()
    {
        var status = Note(_state.Location);
        var report = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 184, FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        void Refresh() { report.Text = LocationDiagnostics(); status.Text = _state.Location; }
        Refresh();
        var cleanup = Check("自动清理上一局的截图", PlayerLocator.CleanupShots, _ => { });
        cleanup.IsCheckedChanged += async (_, _) =>
        {
            bool enabled = cleanup.IsChecked == true;
            if (enabled && !await Confirm("自动清理截图", "开始下一局时，将删除上一局时间范围内符合游戏命名的 PNG 截图。只处理指定目录，不包含子目录。", "开启清理"))
            { cleanup.IsChecked = false; return; }
            PlayerLocator.CleanupShots = enabled;
        };
        var folder = Note(_player.Folder);
        var picker = Btn("更换目录", async () =>
        {
            try
            {
                var list = await StorageProvider.OpenFolderPickerAsync(new()
                {
                    Title = "选择游戏截图文件夹",
                    AllowMultiple = false,
                    SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(_player.Folder)
                });
                if (list.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                PlayerLocator.SaveFolder(path); _player.UseFolder(path);
                folder.Text = path; PollLocation(); Refresh();
            }
            catch (Exception ex) { ShowToast(ex.Message); }
        });
        var open = Btn("打开目录", () =>
        {
            try
            {
                if (Directory.Exists(_player.Folder)) Process.Start(new ProcessStartInfo(_player.Folder) { UseShellExecute = true })?.Dispose();
                else ShowToast("截图目录暂不可用");
            }
            catch (Exception ex) { ShowToast(ex.Message); }
        });
        return Scroll(Stack(Heading("截图目录"), folder, GridOf("*,*", Wide(picker), Wide(open)),
            Note("PNG 写入后约 180 毫秒检测，每 3 秒补扫。未识别日志地图时，按收到新截图时浏览的地图临时投影。"),
            cleanup, Rule(), Heading("定位测试"), status,
            GridOf("*,*", Wide(Btn("测试截图", () => { TestNewestScreenshot(); Refresh(); }, "primary")),
                Wide(Btn("恢复自动", () => { _testFix = null; UpdatePlayerMarker(); PollLocation(); Refresh(); }))),
            Note("测试会忽略对局时间，按当前地图预览最新有效截图。"), Rule(), Heading("定位诊断"), report,
            GridOf("*,*,*", Wide(Btn("刷新", Refresh)), Wide(Btn("复制", () => { Refresh(); CopyText(report.Text ?? ""); })),
                Wide(Btn("保存…", async () =>
                {
                    try
                    {
                        var file = await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = "截图定位诊断.txt", DefaultExtension = "txt" });
                        if (file?.TryGetLocalPath() is { } path) { Refresh(); await File.WriteAllTextAsync(path, report.Text); ShowToast("已保存诊断"); }
                    }
                    catch (Exception ex) { ShowToast(ex.Message); }
                }))), Note("诊断包含本机目录和位置坐标，仅在你选择时复制或保存。")));
    }
}
