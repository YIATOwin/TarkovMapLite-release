using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using QRCoder;
using static TarkovMapLite.Chrome;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using Image = Avalonia.Controls.Image;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private TextBlock _clientCount = Text("", 12, Green);
    private string _qrAddress = "";
    private Bitmap? _qr;
    private TaskEditorWindow? _editor;

    private void StartMobile()
    {
        if (_mobile.Start()) PumpMobile();
        else ShowToast(_mobile.Error ?? "手机端服务无法启动");
    }

    private void StopMobile()
    {
        _mobile.Stop();
        _mobileBadge.Text = "";
        _clientCount.Text = "";
        RenderPanel();
    }

    private void PumpMobile()
    {
        if (!_mobile.Running) return;
        while (_mobile.Actions.TryDequeue(out var action))
        {
            if (HandleTaskAction(action)) continue;
            switch (action.Type)
            {
                case MobileAction.SetMap: SelectMap(action.Value, false); break;
                case MobileAction.SetFloor: _canvas.SetLayer(action.Value); break;
                case "drawing": ReadPhoneDrawing(action.Value); break;
            }
        }
        var s = _mobile.State;
        s.Map = CurrentMap; s.Layer = _canvas.CurrentLayer;
        s.DrawingsJson = CurrentMap == null ? null : _canvas.Drawings?.Snapshot(CurrentMap).MobileJson;
        s.Extracts = _canvas.Extracts; s.Transits = _canvas.Transits;
        s.Player = _canvas.PlayerPosition; s.PlayerForward = _canvas.PlayerForward;
        s.PlayerMapKey = _canvas.PlayerMapKey; s.PlayerPreview = _testFix != null || _previewMapKey.Length > 0;
        s.PlayerWorld = (_testFix ?? _player.Current) is { } f ? new PointF((float)f.X, (float)f.Z) : null;
        WriteTaskState(s);
        s.Flush();
        var clients = _mobile.Clients;
        _mobileBadge.Text = clients > 0 ? $"手机 · {clients} 台在线" : "手机端已开启";
        _clientCount.Text = clients > 0 ? $"{clients} 台设备已连接" : "等待扫码";
    }

    private Control BuildMobile()
    {
        var body = Stack(Heading("局域网同步"));
        if (_mobile.Running)
        {
            var address = _mobile.Address;
            if (_qrAddress != address || _qr == null)
            {
                _qrAddress = address;
                _qr?.Dispose(); _qr = null;
                try
                {
                    using var generator = new QRCodeGenerator();
                    using var data = generator.CreateQrCode(address, QRCodeGenerator.ECCLevel.M);
                    using var code = new PngByteQRCode(data);
                    using var stream = new MemoryStream(code.GetGraphic(8));
                    _qr = new Bitmap(stream);
                }
                catch (Exception) { body.Children.Add(Note("二维码暂不可用，请在手机浏览器中输入下方地址。")); }
            }
            if (_qr != null) body.Children.Add(new Border
            {
                Background = Ink("#FFFFFF"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6),
                Child = new Image { Source = _qr, Width = 218, Height = 218 }
            });
            _clientCount = Text(_clientCount.Text ?? "", 12, Green);
            _clientCount.HorizontalAlignment = HorizontalAlignment.Center; body.Children.Add(_clientCount);
            body.Children.Add(Card(GridOf("*,Auto", Text(address, 12), IconBtn("copy", () => CopyText(address), "复制地址")), 8));
            body.Children.Add(Note("手机与电脑连接同一局域网后扫码。关闭侧栏不会中断连接。请只在可信网络上开启，网络内其他设备也可访问地图及操作任务面板。"));
            body.Children.Add(Wide(Btn("停止服务", StopMobile)));
        }
        else
        {
            body.Children.Add(Note(_mobile.Error ?? "手机端服务已停止。"));
            body.Children.Add(Wide(Btn("启动服务", () => { StartMobile(); RenderPanel(); }, "primary")));
        }
        return Scroll(body);
    }

    private Control BuildSettings()
    {
        var auto = Check("启动时检查更新", _updateSettings.AutoCheck, v =>
        {
            _updateSettings = _updateSettings with { AutoCheck = v };
            _updateSettings.Save();
        });
        var reload = Wide(Btn(_refreshing ? "刷新中…" : "刷新任务和地图数据", async () => { var task = RefreshData(); RenderPanel(); await task; }));
        reload.IsEnabled = !_refreshing;
        return Scroll(Stack(
            Heading("定位与连接"),
            ListRow("悬浮小地图", _miniOptions.Enabled ? "已置顶 · 调整范围和撤离目标" : "置顶显示位置和撤离方向",
                () => OpenSection(Section.MiniMap), Chrome.Icon("compass")),
            ListRow("截图定位", _state.Poll, () => OpenSection(Section.Location), Chrome.Icon("locate")),
            ListRow("手机同步", _mobile.Running ? "服务运行中" : "扫码连接局域网", () => OpenSection(Section.Mobile), Chrome.Icon("mobile")),
            Rule(), Heading("数据"),
            Card(Stack(Text(TarkovData.Status, 13, Main, true), Note(_log.Status), reload)),
            ListRow("任务维护", "管理修订 JSON、目标和任务点位", OpenEditor, Chrome.Icon("tasks")),
            Rule(), Heading("TarkovMapLite  v" + AppUpdate.DisplayVersion(AppUpdate.CurrentVersion)),
            ListRow("软件更新", _updateMessage, () => OpenSection(Section.Updates), Chrome.Icon("download")),
            auto, Rule(), Heading("快捷键"),
            Note("Ctrl + F    全局搜索\nR    复位地图      + / −    缩放\nEsc    收起详情或侧栏\nCtrl + 方向键    微调地图标定\nCtrl + 0    重置当前地图标定")));
    }

    private async void OpenEditor()
    {
        if (_editor != null) { _editor.Activate(); return; }
        try
        {
            _editor = new TaskEditorWindow();
            _editor.Saved += () => ApplyMap();
            await _editor.ShowDialog(this);
        }
        catch (Exception ex) { ShowToast("无法打开任务维护  " + ex.Message); }
        finally { _editor = null; }
    }

    private async Task<bool> Confirm(string title, string description, string accept)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 412,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Icon = Icon
        };
        var cancel = Btn("取消", () => dialog.Close(false)); cancel.IsCancel = true;
        var yes = Btn(accept, () => dialog.Close(true));
        var buttons = Row(cancel, yes); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Stack(Text(title, 17, Main, true), Note(description), buttons);
        content.Spacing = 18; content.Margin = new Thickness(22); dialog.Content = content;
        return await dialog.ShowDialog<bool>(this);
    }
}
