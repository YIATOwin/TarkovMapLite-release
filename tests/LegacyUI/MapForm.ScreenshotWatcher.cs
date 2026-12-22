namespace TarkovMapLite;

internal sealed partial class MapForm
{
    private readonly Label _pollStatus = new();
    private readonly System.Windows.Forms.Timer _shotDelay = new() { Interval = 180 };
    private FileSystemWatcher? _shotWatcher;
    private string _watchError = "";
    private string _previewMapKey = "";
    private long _nextPollTick;
    private DateTime? _lastPeriodicPoll, _lastEventPoll, _lastFileEvent;

    // 监听文件而非键盘，兼容改键、后台和先写临时文件再改名的截图方式。
    // 所有回调通过窗口消息队列串行执行，与补扫共用同一套日志、时间和去重规则。
    private void EnsureScreenshotWatcher()
    {
        var folder = _player.Folder;
        var exists = Directory.Exists(folder);
        if (_shotWatcher != null && exists &&
            string.Equals(_shotWatcher.Path, folder, StringComparison.OrdinalIgnoreCase)) return;

        StopScreenshotWatcher();
        if (!exists)
        {
            _watchError = "截图目录不存在或无法访问";
            return;
        }
        try
        {
            _shotWatcher = new FileSystemWatcher(folder, "*.png")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                SynchronizingObject = this
            };
            _shotWatcher.Created += ScreenshotChanged;
            _shotWatcher.Changed += ScreenshotChanged;
            _shotWatcher.Renamed += ScreenshotChanged;
            _shotWatcher.Error += WatcherError;
            _shotWatcher.EnableRaisingEvents = true;
            _watchError = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                  or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            _watchError = ex.Message;
            StopScreenshotWatcher();
        }
    }

    private void StopScreenshotWatcher()
    {
        _shotDelay.Stop();
        var previous = _shotWatcher;
        _shotWatcher = null;
        previous?.Dispose();
    }

    private void ScreenshotChanged(object sender, FileSystemEventArgs e)
    {
        // 已排队的旧目录通知可能在切换目录后到达，不能影响新目录或已关闭的窗口。
        if (sender != _shotWatcher || Disposing || IsDisposed ||
            !e.FullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return;
        _lastFileEvent = DateTime.Now;
        // 一张图常有多次写入通知。合并同一小段时间内的事件，持续写入也不会无限推迟。
        if (!_shotDelay.Enabled) _shotDelay.Start();
        UpdatePollStatus();
    }

    private void WatcherError(object sender, ErrorEventArgs e)
    {
        if (sender != _shotWatcher || Disposing || IsDisposed) return;
        _watchError = e.GetException().Message;
        StopScreenshotWatcher(); // 下次补扫重新建立监听
        UpdatePollStatus();
    }

    private void UpdatePollStatus()
    {
        var remaining = Math.Max(0, _nextPollTick - Environment.TickCount64);
        var seconds = (remaining + 999) / 1000;
        var mode = _shotWatcher == null ? "仅轮询" : "监听中 · 轮询";
        var text = !_timer.Enabled ? "轮询已停" :
            _shotDelay.Enabled ? "检测新截图…" :
            seconds == 0 ? "正在轮询…" : $"{mode} {seconds}s";
        if (_pollStatus.Text != text) _pollStatus.Text = text;
        _pollStatus.ForeColor = _shotWatcher == null || !_timer.Enabled ? UiTokens.Warn : UiTokens.Ok;
    }
}
