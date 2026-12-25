using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using static TarkovMapLite.Chrome;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private MiniMapOptions _miniOptions = MiniMapOptions.Load();
    private MiniMapWindow? _miniWindow;
    private MapMarker? _pinnedExit;
    private Action<MiniMapFrame>? _refreshMiniPanel;

    private MiniMapFrame MiniFrame()
    {
        var fix = _testFix ?? _player.Current;
        var map = fix != null ? MapPack.Find(_canvas.PlayerMapKey) : null;
        if (map == null) fix = null;
        map ??= CurrentMap!;
        IReadOnlyList<MapMarker> exits = TarkovData.Extracts.TryGetValue(map.Data, out var data) ? data : Array.Empty<MapMarker>();
        // Refreshing the online snapshot replaces the marker objects even mid-raid.
        if (_pinnedExit is { } pinned && !exits.Contains(pinned))
            _pinnedExit = exits.FirstOrDefault(m => m.Name == pinned.Name && m.Note == pinned.Note &&
                Math.Abs(m.X - pinned.X) < .5 && Math.Abs(m.Z - pinned.Z) < .5);
        var mode = _testFix != null ? "测试" : _raidMapKey.Length == 0 ? "临时" :
            _player.ReadProblem ? "上次" : "";
        return new MiniMapFrame(map, fix, fix == null ? null : _canvas.PlayerPosition,
            _canvas.PlayerForward, _canvas.PlayerFloor, mode, exits, _pinnedExit) { Markings = _drawings.For(map).Snapshot(map) };
    }

    private void SyncMiniMap()
    {
        if (_closed || CurrentMap == null || (!_miniOptions.Enabled && _state.Panel != Section.MiniMap)) return;
        var frame = MiniFrame();
        if (_state.Panel == Section.MiniMap) _refreshMiniPanel?.Invoke(frame);
        if (!_miniOptions.Enabled) return;
        if (_miniWindow == null)
        {
            var window = new MiniMapWindow(_canvas.Tiles);
            _miniWindow = window;
            window.Configure(_miniOptions);
            PositionMiniMap();
            window.UpdateFrame(frame, _miniOptions);
            window.Closed += (_, _) =>
            {
                if (_miniWindow != window) return;
                _miniWindow = null;
                _miniOptions = _miniOptions with { Enabled = false, Left = window.Position.X, Top = window.Position.Y };
                _miniOptions.Save();
                if (!_closed && _state.Panel is Section.MiniMap or Section.Settings) RenderPanel();
            };
            window.Show();
        }
        else _miniWindow.UpdateFrame(frame, _miniOptions);
    }

    private void PositionMiniMap()
    {
        if (_miniWindow is not { } window) return;
        // DesktopChecks uses an isolated, off-screen host.
        if (_offline) { window.Position = new PixelPoint(-5000, -5000); return; }
        PixelPoint? saved = _miniOptions.Left is int x && _miniOptions.Top is int y ? new PixelPoint(x, y) : null;
        var screen = saved.HasValue ? Screens.ScreenFromPoint(saved.Value) : null;
        if (screen == null || saved == null || !screen.WorkingArea.Contains(saved.Value))
        {
            saved = null;
            screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        }
        if (screen != null)
            window.Position = MiniMapWindow.Place(screen.WorkingArea, screen.Scaling, window.Width, window.Height, saved);
    }

    private void SaveMiniPosition()
    {
        if (_miniWindow is not { IsVisible: true } window || _offline) return;
        _miniOptions = _miniOptions with { Left = window.Position.X, Top = window.Position.Y };
    }

    private void CloseMiniMap()
    {
        if (_miniWindow is not { } window) return;
        SaveMiniPosition();
        _miniOptions.Save();
        _miniWindow = null;
        window.Close();
    }

    private void ConfigureMiniMap(MiniMapOptions options, bool resetPosition = false)
    {
        var resize = options.Width != _miniOptions.Width || options.Round != _miniOptions.Round;
        _miniOptions = options;
        if (resetPosition) _miniOptions = options with { Left = null, Top = null };
        else SaveMiniPosition();
        if (!options.Enabled && _miniWindow != null) CloseMiniMap();
        else _miniOptions.Save();
        if (_miniWindow != null)
        {
            _miniWindow.Configure(_miniOptions);
            if (resetPosition || resize) PositionMiniMap();
        }
        SyncMiniMap();
    }

    private sealed record ExitChoice(string Label, string Audience, MapMarker? Exit = null)
    {
        public override string ToString() => Label;
    }

    private Control BuildMiniMapFadeSettings()
    {
        static NumericUpDown Number(int value, int min, int max, int step) => new()
        {
            Minimum = min, Maximum = max, Increment = step, Value = value,
            ClipValueToMinMax = true, FormatString = "0",
            ParsingNumberStyle = System.Globalization.NumberStyles.Integer,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            Padding = new Thickness(4), CornerRadius = new CornerRadius(7),
            Background = Raised, BorderBrush = Line
        };

        var active = Number(_miniOptions.ActiveOpacity, _miniOptions.IdleOpacity, 100, 5);
        var hold = Number(_miniOptions.HoldSeconds, 1, MiniMapOptions.MaxHoldSeconds, 1);
        var idle = Number(_miniOptions.IdleOpacity, MiniMapOptions.MinOpacity, _miniOptions.ActiveOpacity, 5);
        var fields = Stack(
            GridOf("*,136", Text("定位后不透明度 (%)"), active),
            GridOf("*,136", Text("停留时间 (秒)"), hold),
            GridOf("*,136", Text("淡化后不透明度 (%)"), idle));
        fields.IsEnabled = _miniOptions.AutoFade;
        var toggle = Check("定位后自动淡化", _miniOptions.AutoFade, enabled =>
        {
            fields.IsEnabled = enabled;
            ConfigureMiniMap(_miniOptions with { AutoFade = enabled });
        });
        active.ValueChanged += (_, _) =>
        {
            if (active.Value is not { } value) return;
            idle.Maximum = value;
            ConfigureMiniMap(_miniOptions with { ActiveOpacity = (int)value });
        };
        hold.ValueChanged += (_, _) =>
        {
            if (hold.Value is { } value) ConfigureMiniMap(_miniOptions with { HoldSeconds = (int)value });
        };
        idle.ValueChanged += (_, _) =>
        {
            if (idle.Value is not { } value) return;
            active.Minimum = value;
            ConfigureMiniMap(_miniOptions with { IdleOpacity = (int)value });
        };
        return Stack(toggle, fields, Note("每次新定位重新计时。不透明度越低，遮挡越少。"));
    }

    private Control BuildMiniMapSettings()
    {
        var enabled = Check("开启置顶悬浮窗", _miniOptions.Enabled,
            value => ConfigureMiniMap(_miniOptions with { Enabled = value }));
        var locked = Check("锁定位置并穿透鼠标", _miniOptions.Locked,
            value => ConfigureMiniMap(_miniOptions with { Locked = value }));
        var reset = Btn("重置位置", () => ConfigureMiniMap(_miniOptions, true), "ghost");
        var status = Note("");
        var round = Wide(Btn("圆形", () => ConfigureMiniMap(_miniOptions with { Round = true })));
        var rectangle = Wide(Btn("矩形", () => ConfigureMiniMap(_miniOptions with { Round = false })));

        static ComboBox Options(int[] choices, int current, string unit, Action<int> choose)
        {
            var input = new ComboBox
            {
                ItemsSource = choices.Select(n => n + unit).ToArray(),
                SelectedIndex = Array.IndexOf(choices, current),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            input.SelectionChanged += (_, _) =>
            {
                if (input.SelectedIndex >= 0) choose(choices[input.SelectedIndex]);
            };
            return input;
        }
        var width = Options(MiniMapOptions.Sizes, _miniOptions.Width, " px",
            v => ConfigureMiniMap(_miniOptions with { Width = v }));
        var range = Options(MiniMapOptions.Spans, _miniOptions.SpanMeters, " 米",
            v => ConfigureMiniMap(_miniOptions with { SpanMeters = v }));

        var target = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 300 };
        var mapTitle = Heading("");
        var guide = Note("");
        bool syncing = false;
        IReadOnlyList<MapMarker>? loaded = null;
        var choices = new List<ExitChoice>();
        target.SelectionChanged += (_, _) =>
        {
            if (syncing || target.SelectedItem is not ExitChoice choice) return;
            _pinnedExit = choice.Exit;
            ConfigureMiniMap(_miniOptions with { Audience = choice.Exit == null ? choice.Audience : _miniOptions.Audience });
        };
        _refreshMiniPanel = frame =>
        {
            round.Classes.Set("selected", _miniOptions.Round);
            rectangle.Classes.Set("selected", !_miniOptions.Round);
            status.Text = !frame.HasPosition ? frame.Fix == null ? "等待游戏截图" : "坐标超出地图，请核对当前地图" :
                $"{frame.Map.DisplayName}  ·  {frame.Fix!.CapturedAt:HH:mm:ss}  {frame.Mode}";
            mapTitle.Text = "撤离指引  ·  " + frame.Map.DisplayName;
            syncing = true;
            try
            {
                if (loaded != frame.Exits)
                {
                    loaded = frame.Exits;
                    choices = [new("自动 · 最近的撤离点", ""), new("自动 · PMC 和通用", "pmc"), new("自动 · Scav 和通用", "scav")];
                    foreach (var group in loaded.Where(m => MiniMapFrame.Matches(m, ""))
                                 .GroupBy(e => (e.Name, Side: MiniMapFrame.Side(e))))
                    {
                        int index = 0;
                        foreach (var exit in group)
                        {
                            var label = exit.Name + (group.Count() > 1 ? $" #{++index}" : "");
                            if (group.Key.Side != "") label += " · " + group.Key.Side;
                            choices.Add(new ExitChoice(label, "", exit));
                        }
                    }
                    target.ItemsSource = choices;
                }
                var selected = choices.FindIndex(c => c.Exit == frame.Pinned &&
                    (c.Exit != null || c.Audience == _miniOptions.Audience));
                if (target.SelectedIndex != selected) target.SelectedIndex = selected;
            }
            finally { syncing = false; }
            var destination = frame.Destination(_miniOptions.Audience);
            guide.Text = frame.Exits.Count == 0 ? "当前地图暂无撤离点数据。" :
                destination != null ? $"{destination.Name}  ·  直线距离 {frame.Distance(destination):0} 米" :
                frame.HasPosition ? "没有匹配的撤离点，请切换阵营或指定目标。" : "定位后显示距离与方向。";
        };
        _refreshMiniPanel(MiniFrame());

        return Scroll(Stack(GridOf("*,Auto", enabled, reset), status, locked,
            Note("解锁可拖动。主窗口最小化后仍显示小地图。"),
            Rule(), Heading("窗口形状"), GridOf("*,*", round, rectangle),
            GridOf("*,*", Stack(Heading("窗口宽度"), width), Stack(Heading("缩放 · 横向范围"), range)),
            Note("范围越小，地图越放大。截图后自动跟随位置和楼层。"),
            Rule(), BuildMiniMapFadeSettings(),
            Rule(), mapTitle, target, guide,
            Note("绿箭头指向范围外的目标，进入范围后显示撤离图标。↑ ↓ 提示楼层差。指定目标在新一局解除。仅指示直线方向，开放条件与路线请以局内为准。"),
            Rule(), GridOf("*,*", Wide(Btn("测试截图", TestNewestScreenshot)),
                Wide(Btn("恢复自动", () => { _testFix = null; UpdatePlayerMarker(); PollLocation(); })))));
    }
}
