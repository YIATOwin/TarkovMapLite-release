using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using System.Diagnostics;
using static TarkovMapLite.Chrome;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private CancellationTokenSource? _downloadCancel;
    private UpdateSettings _updateSettings = UpdateSettings.Load();
    private ReleaseOffer? _updateOffer;
    private UpdateDownload? _updateDownload;
    private UpdateTicket? _updateTicket;
    private bool _updateBusy, _closingForUpdate;
    private string _updateMessage = UpdateInstaller.LastOutcome()?.Message ?? "检查版本与设置下载代理";
    private UpdateProgress? _updateProgress;
    private Action? _updateUI;
    private async Task CheckAtStartup()
    {
        try
        {
            await Task.Delay(4000, _lifetime.Token);
            _ = Task.Run(UpdateFiles.CleanOldSessions);
            if (_updateSettings.AutoCheck) await CheckSoftwareUpdateAsync(false);
        }
        catch (OperationCanceledException) { }
    }

    private void CloseUpdates()
    {
        if (!_closingForUpdate) _updateTicket?.Cancel();
        _downloadCancel?.Cancel();
        if (!_closingForUpdate && _updateDownload != null) UpdateFiles.CleanSession(_updateDownload.Directory);
    }

    private void NotifySoftwareUpdate()
    {
        if (_closed) return;
        _offerBadge.IsVisible = _updateOffer != null && _updateSettings.SkippedVersion != _updateOffer.Tag;
        _offerBadge.Content = _downloadCancel != null ? "下载 " + (_updateProgress?.Percent ?? 0) + "%" :
            _updateDownload != null ? "更新已就绪" : "新版 " + _updateOffer?.Tag;
        if (_state.Panel == Section.Updates) _updateUI?.Invoke();
    }

    private Control BuildUpdates()
    {
        var message = Note(_updateMessage);
        var release = Note("");
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 5 };
        var check = Wide(Btn("检查更新", async () => await CheckSoftwareUpdateAsync(true)));
        var download = Wide(Btn("下载更新", async () => await DownloadSoftwareUpdateAsync(), "primary"));
        var cancel = Wide(Btn("取消下载", CancelSoftwareDownload));
        var install = Wide(Btn("重启并更新", async () => await InstallSoftwareUpdateAsync(), "primary"));
        var skip = Wide(Btn("跳过此版本", SkipSoftwareVersion, "ghost"));
        var page = Wide(Btn("打开下载页面", () => OpenLink(_updateOffer?.Page.ToString() ?? AppUpdate.ReleasePage), "ghost"));
        var auto = Check("启动时自动检查", _updateSettings.AutoCheck, v =>
        {
            _updateSettings = _updateSettings with { AutoCheck = v }; _updateSettings.Save();
        });
        var mode = new ComboBox
        {
            ItemsSource = new[] { "跟随系统代理", "直接连接", "自定义 HTTP / HTTPS 代理" },
            SelectedIndex = _updateSettings.ProxyMode switch { "direct" => 1, "custom" => 2, _ => 0 },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var proxy = new TextBox { Text = _updateSettings.ProxyUrl, Watermark = "http://127.0.0.1:7890", IsVisible = mode.SelectedIndex == 2 };
        mode.SelectionChanged += (_, _) => proxy.IsVisible = mode.SelectedIndex == 2;
        var save = Wide(Btn("保存连接设置", () =>
        {
            try { SaveSoftwareUpdateSettings(auto.IsChecked == true, mode.SelectedIndex switch { 1 => "direct", 2 => "custom", _ => "system" }, proxy.Text ?? ""); }
            catch (Exception ex) { ShowToast(ex.Message); }
        }));
        _updateUI = () =>
        {
            var offered = _updateOffer != null && _updateSettings.SkippedVersion != _updateOffer.Tag;
            message.Text = _updateMessage;
            progress.IsVisible = cancel.IsVisible = _downloadCancel != null;
            progress.Value = _updateProgress?.Percent ?? 0;
            release.IsVisible = offered;
            release.Text = _updateOffer?.Notes ?? "";
            install.IsVisible = _updateDownload != null;
            download.IsVisible = offered && _updateDownload == null && !cancel.IsVisible;
            skip.IsVisible = offered && !cancel.IsVisible;
            check.IsEnabled = save.IsEnabled = download.IsEnabled = skip.IsEnabled = install.IsEnabled = mode.IsEnabled = proxy.IsEnabled = !_updateBusy;
        };
        _updateUI();
        return Scroll(Stack(Heading("当前版本  v" + AppUpdate.DisplayVersion(AppUpdate.CurrentVersion)), message, progress,
            install, download, cancel, check, skip, page, auto, Rule(), Heading("更新连接"), mode, proxy, save,
            Note("代理仅用于软件更新。下载完成后，由你选择何时重启。"), release));
    }
    internal async Task CheckSoftwareUpdateAsync(bool manual)
    {
        if (_updateBusy || _closed) return;
        _updateBusy = true; _updateMessage = "正在检查软件新版…"; NotifySoftwareUpdate();
        try
        {
            using var service = new AppUpdate(_updateSettings);
            var result = await service.CheckAsync(AppUpdate.CurrentVersion, _lifetime.Token);
            if (_closed) return;
            _updateSettings = _updateSettings with { LastCheck = DateTimeOffset.Now }; _updateSettings.Save();
            if (_updateDownload != null && _updateDownload.Offer.Tag != result.Offer?.Tag)
            { UpdateFiles.CleanSession(_updateDownload.Directory); _updateDownload = null; }
            _updateOffer = result.Offer;
            if (manual && _updateOffer != null && _updateSettings.SkippedVersion == _updateOffer.Tag)
            { _updateSettings = _updateSettings with { SkippedVersion = "" }; _updateSettings.Save(); }
            _updateMessage = _updateOffer == null ? $"当前版本无需更新。最新正式发布：{result.LatestTag}。" :
                _updateSettings.SkippedVersion == _updateOffer.Tag ? $"已跳过 {_updateOffer.Tag}，其他版本仍会提示。" :
                $"发现 {_updateOffer.Tag}，可下载更新。下载不会关闭当前程序。";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { _updateMessage = "检查未完成：" + FriendlyUpdateError(ex); }
        finally { _updateBusy = false; NotifySoftwareUpdate(); }
    }
    internal async Task DownloadSoftwareUpdateAsync()
    {
        if (_updateBusy || _updateOffer == null || _updateDownload != null) return;
        _updateBusy = true; _updateProgress = new(0, _updateOffer.Size);
        _downloadCancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _updateMessage = "正在下载新版；可以取消，也可以关闭此面板让下载继续。"; NotifySoftwareUpdate();
        try
        {
            using var service = new AppUpdate(_updateSettings);
            _updateDownload = await service.DownloadAsync(_updateOffer, new Progress<UpdateProgress>(value =>
            { _updateProgress = value; NotifySoftwareUpdate(); }), _downloadCancel.Token);
            _updateMessage = "下载及校验完成。点击“重启并更新”后才会关闭程序并替换。";
        }
        catch (OperationCanceledException) { _updateMessage = "下载已取消，当前程序可继续使用。"; }
        catch (Exception ex) { _updateMessage = "下载未完成：" + FriendlyUpdateError(ex); }
        finally { _downloadCancel?.Dispose(); _downloadCancel = null; _updateBusy = false; NotifySoftwareUpdate(); }
    }
    internal void CancelSoftwareDownload() => _downloadCancel?.Cancel();
    internal void SkipSoftwareVersion()
    {
        if (_updateBusy || _updateOffer == null) return;
        _updateSettings = _updateSettings with { SkippedVersion = _updateOffer.Tag }; _updateSettings.Save();
        if (_updateDownload != null) { UpdateFiles.CleanSession(_updateDownload.Directory); _updateDownload = null; }
        _updateMessage = "已跳过 " + _updateOffer.Tag + "，可以手动检查重新显示。"; NotifySoftwareUpdate();
    }
    internal void SaveSoftwareUpdateSettings(bool automatic, string mode, string proxy)
    {
        if (_updateBusy) throw new InvalidOperationException("当前正在检查或下载，请完成后再修改连接设置。");
        if (mode == "custom") proxy = UpdateSettings.ValidateProxy(proxy).AbsoluteUri;
        _updateSettings = _updateSettings with { AutoCheck = automatic, ProxyMode = mode, ProxyUrl = proxy.Trim() };
        _updateSettings.Save(); _updateMessage = "更新设置已保存；代理仅用于软件版本检查与程序下载。"; NotifySoftwareUpdate();
    }
    internal async Task InstallSoftwareUpdateAsync()
    {
        if (_updateBusy || _updateDownload == null) return;
        _updateBusy = true; _updateMessage = "正在准备更新，准备失败时当前程序会保持运行。"; NotifySoftwareUpdate();
        try
        {
            using var parent = Process.GetCurrentProcess();
            var target = Environment.ProcessPath ?? throw new IOException("无法确定当前程序路径，请手动下载更新。");
            _updateTicket = await Task.Run(() => UpdateInstaller.Prepare(_updateDownload, target, parent, target));
            _lifetime.Token.ThrowIfCancellationRequested();
            await UpdateInstaller.StartHelperAsync(_updateTicket, _lifetime.Token);
            _closingForUpdate = true; Close();
        }
        catch (OperationCanceledException) { _updateTicket?.Cancel(); }
        catch (Exception ex) { _updateTicket?.Cancel(); _updateMessage = "无法开始更新：" + FriendlyUpdateError(ex); }
        finally { _updateBusy = false; NotifySoftwareUpdate(); }
    }
    private static string FriendlyUpdateError(Exception error) => error is OperationCanceledException
        ? "连接超时，可检查代理设置后重试，或打开下载页面。" : error.Message;
}
