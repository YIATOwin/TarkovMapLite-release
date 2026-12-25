using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Data;
using Avalonia.VisualTree;
using System.Diagnostics;
using static TarkovMapLite.Chrome;
using Key = Avalonia.Input.Key;
using ABrush = Avalonia.Media.IBrush;
using Brushes = Avalonia.Media.Brushes;

namespace TarkovMapLite;

internal sealed partial class MainWindow : Window
{
    private readonly WorkspaceState _state = new();
    private readonly Dictionary<Section, Button> _nav = [];
    private readonly MapCanvas _canvas = new();
    private readonly TaskLog _log = new();
    private readonly PlayerLocator _player = new();
    private readonly MapViewSettings _viewSettings = MapViewSettings.Load();
    private readonly LocalServer _mobile;
    private readonly string[] _arguments;
    private readonly bool _offline;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Border _panel = new() { Width = 348, Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1, 0, 0, 0), ZIndex = 20 };
    private readonly TextBlock _panelTitle = Text("", 18, Main, true);
    private readonly Grid _pages = new();
    private readonly TextBox _search = new() { Watermark = "搜索地点、任务、物品", MinWidth = 130, Height = 36, MaxWidth = 480 };
    private readonly TextBlock _toastText = Note("");
    private readonly Border _toast = new()
    {
        IsVisible = false,
        CornerRadius = new(9),
        Background = Ink("#F3232E35"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(16, 0, 16, 52),
        Padding = new Thickness(16, 10),
        IsHitTestVisible = false,
        MaxWidth = 420
    };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(2300) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(190) };
    private readonly Button _variantButton = new();
    private readonly TextBlock _dataNote = Text("", 11, Muted);
    private readonly TextBlock _locationText = Text("", 12);
    private readonly TextBlock _pollText = Text("", 12, Green, true);
    private readonly TextBlock _mobileBadge = Text("", 11, Green);
    private readonly Button _offerBadge = new() { IsVisible = false };
    private readonly TextBlock _brand = Text("TarkovMapLite", 15, Main, true);
    private readonly Button _backPanel = new();
    private Control _tasks = null!;
    private Control? _temporary;
    private Section _lastPage;
    private bool _started, _refreshing, _closed;
    private string _normalBounds = "";
    private MapProjection? CurrentMap => _canvas.Map;
    internal bool Ready { get; private set; }

    public MainWindow(string[] arguments, bool offline = false)
    {
        _arguments = arguments;
        _offline = offline;
        _mobile = new LocalServer(loopbackOnly: offline);
        Title = "TarkovMapLite";
        Width = 1280; Height = 800; MinWidth = 770; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        using (var icon = Assets.Open("app.ico")) if (icon != null) Icon = new WindowIcon(icon);
        DataContext = _state;
        _viewSettings.ApplyLayers(_canvas);
        _canvas.Log = _log;
        _canvas.FloorRequested += _canvas.SetLayer;
        _canvas.ViewChanged += OnMapViewChanged;
        _canvas.CopyRequested += CopyText;
        _canvas.TaskRequested += id => { OpenSection(Section.Tasks); SelectTask(id); };
        _player.Changed += OnNewScreenshot;
        _log.MapLoading += key => BeginRaid(key, _log.LastSceneAt);
        _log.Changed += OnLogChange;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.IsVisible = false; };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); SearchNow(); };
        _state.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(WorkspaceState.Panel)) RenderPanel(); };
        Content = BuildWorkspace();
        RestoreWindow();
        Opened += (_, _) => Start();
        PositionChanged += (_, _) => RecordBounds();
        SizeChanged += (_, _) => { RecordBounds(); ResizeWorkspace(); };
        Closed += (_, _) => ShutdownWorkspace();
        AddHandler(KeyDownEvent, WindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private Grid BuildWorkspace()
    {
        var root = new Grid { ColumnDefinitions = new("74,*,Auto"), RowDefinitions = new("62,*,38") };
        var rail = BuildRail();
        Grid.SetRowSpan(rail, 3);
        root.Children.Add(rail);
        var top = BuildHeader();
        Grid.SetColumnSpan(top, 2); root.Children.Add(At(top, 1));
        _toastText.Foreground = Main;
        _toast.Child = _toastText;
        var zoom = Stack(IconBtn("locate", GoToPlayer, "回到玩家位置", ""), Rule(),
            IconBtn("plus", () => _canvas.ZoomBy(1.25), "放大  +"),
            IconBtn("minus", () => _canvas.ZoomBy(.8), "缩小  −"),
            IconBtn("fit", _canvas.Fit, "显示整张地图  R"));
        zoom.Spacing = 2;
        var controls = Card(zoom, 4);
        controls.Background = Ink("#EF151B20"); controls.HorizontalAlignment = HorizontalAlignment.Right;
        controls.VerticalAlignment = VerticalAlignment.Bottom; controls.Margin = new Thickness(0, 0, 18, 18);
        root.Children.Add(At(new Grid { ClipToBounds = true, Children = { _canvas, controls, _toast } }, 1, 1));

        var panelLayout = new Grid { RowDefinitions = new("56,*") };
        _backPanel.Content = Chrome.Icon("back", 18);
        _backPanel.Classes.Add("ghost"); _backPanel.Padding = new Thickness(5);
        _backPanel.Click += (_, _) => OpenSection(Section.Settings);
        var head = GridOf("Auto,*,Auto", _backPanel, _panelTitle, IconBtn("close", () => OpenSection(Section.None), "收起侧栏  Esc"));
        head.Margin = new Thickness(10, 0, 12, 0);
        panelLayout.Children.Add(head); panelLayout.Children.Add(At(_pages, 0, 1));
        _panel.Child = panelLayout;
        root.Children.Add(At(_panel, 2, 1));
        _pollText.Bind(TextBlock.TextProperty, new Binding(nameof(WorkspaceState.Poll)));
        _locationText.Bind(TextBlock.TextProperty, new Binding(nameof(WorkspaceState.Location)));
        _dataNote.Bind(TextBlock.TextProperty, new Binding(nameof(WorkspaceState.Data)));
        var live = Btn(Row(Chrome.Icon("locate", 15, Green), _pollText), () => Toggle(Section.Location), "ghost", "查看截图监听和诊断");
        var status = GridOf("Auto,*,Auto,Auto", live, _locationText, _mobileBadge, _dataNote);
        var footer = new Border { Child = status, Padding = new Thickness(3, 0, 18, 0), Background = Surface, BorderBrush = Line, BorderThickness = new(0, 1, 0, 0) };
        Grid.SetColumnSpan(footer, 2); root.Children.Add(At(footer, 1, 2));
        return root;
    }

    private Control BuildRail()
    {
        var nav = new Grid { RowDefinitions = new("62,*,Auto"), Background = Ink("#101417") };
        var compass = new Border
        {
            Background = Sand,
            CornerRadius = new CornerRadius(12),
            Height = 38,
            Width = 38,
            Child = Chrome.Icon("compass", 28, Ink("#1A1B19"))
        };
        nav.Children.Add(compass);
        Button Make(Section page, string name, string label)
        {
            var b = Btn("", () => Toggle(page), "ghost", WorkspaceState.Title(page));
            b.Padding = new Thickness(0); b.Width = 58; b.Height = 56;
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.Tag = (name, label);
            _nav.Add(page, b);
            return b;
        }
        var tools = Stack(Make(Section.Maps, "maps", "地图"), Make(Section.Layers, "layers", "图层"),
            Make(Section.Tasks, "tasks", "任务"), Make(Section.Keys, "keys", "钥匙"), Make(Section.Items, "items", "物品"));
        tools.Margin = new Thickness(0, 8); tools.Spacing = 4;
        nav.Children.Add(At(tools, 0, 1));
        var system = Stack(Make(Section.Mobile, "mobile", "手机"), Make(Section.Settings, "settings", "设置"));
        system.Spacing = 4; system.Margin = new Thickness(0, 0, 0, 9);
        nav.Children.Add(At(system, 0, 2));
        RefreshRail();
        return new Border { Child = nav, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Line };
    }

    private void RefreshRail()
    {
        foreach (var (section, b) in _nav)
        {
            var (name, label) = ((string, string))b.Tag!;
            bool active = _state.Panel == section || (section == Section.Settings && _state.Panel is Section.Updates or Section.Location or Section.MiniMap);
            b.Classes.Set("selected", active);
            var tone = active ? Sand : section == Section.Mobile && _mobile.Running ? Green : Muted;
            var t = Text(label, 11.5, tone, active); t.HorizontalAlignment = HorizontalAlignment.Center;
            var group = Stack(Chrome.Icon(name, 22, tone), t); group.Spacing = 3;
            b.Content = group;
        }
    }

    private Border BuildHeader()
    {
        var mapTitle = Text("", 15, Main, true); mapTitle.Bind(TextBlock.TextProperty, new Binding(nameof(WorkspaceState.MapName)));
        var mapBtn = Btn(Row(mapTitle, Chrome.Icon("chevron", 15)), () => Toggle(Section.Maps), "ghost", "切换地图");
        _variantButton.Click += (_, _) => SwitchVariant();
        _variantButton.FontSize = 12;
        _variantButton.Padding = new Thickness(10, 4);
        _offerBadge.Classes.Add("primary"); _offerBadge.Click += (_, _) => OpenSection(Section.Updates);
        _search.InnerLeftContent = new Border { Child = Chrome.Icon("search", 17), Margin = new Thickness(10, 0, 0, 0) };
        var clear = IconBtn("close", () => { _search.Text = ""; _canvas.Focus(); }, "清空搜索");
        clear.IsVisible = false; _search.InnerRightContent = clear;
        _search.TextChanged += (_, _) =>
        {
            clear.IsVisible = !string.IsNullOrEmpty(_search.Text);
            _searchTimer.Stop(); _searchTimer.Start();
        };
        _search.GotFocus += (_, _) => { if (!string.IsNullOrWhiteSpace(_search.Text)) SearchNow(); };
        var header = GridOf("Auto,Auto,*,Auto,Auto,Auto", _brand, mapBtn, DrawingHeader(), _penButton, _variantButton, _offerBadge);
        _brand.Margin = new Thickness(0, 0, 14, 0);
        return new Border { Child = header, Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(18, 0, 12, 0) };
    }

    private void ResizeWorkspace()
    {
        _brand.IsVisible = Bounds.Width >= 1040;
        _dataNote.IsVisible = Bounds.Width >= 915;
        _panel.Width = Bounds.Width >= 1480 ? 372 : 348;
    }

    private void Toggle(Section next) => OpenSection(_state.Panel == next ? Section.None : next);
    private void OpenSection(Section page)
    {
        if (page != Section.Search && _state.Panel == Section.Search)
        {
            _search.Text = "";
            _searchTimer.Stop();
        }
        if (page == Section.Mobile && !_mobile.Running) StartMobile();
        if (page == _state.Panel) RenderPanel(); else _state.Panel = page;
    }

    private void RenderPanel()
    {
        var page = _state.Panel;
        _panel.IsVisible = page != Section.None;
        _backPanel.IsVisible = page is Section.Location or Section.MiniMap or Section.Updates;
        _panelTitle.Text = WorkspaceState.Title(page);
        _tasks.IsVisible = page == Section.Tasks;
        if (page != Section.MiniMap) _refreshMiniPanel = null;
        LayoutTaskDrawer();
        if (_temporary != null) { _pages.Children.Remove(_temporary); _temporary = null; }
        _showDrawings = null;
        _temporary = page switch
        {
            Section.Maps => BuildMaps(),
            Section.Layers => BuildLayers(),
            Section.Keys => BuildKeys(),
            Section.Items => BuildItems(),
            Section.Mobile => BuildMobile(),
            Section.Settings => BuildSettings(),
            Section.Location => BuildLocation(),
            Section.MiniMap => BuildMiniMapSettings(),
            Section.Updates => BuildUpdates(),
            Section.Search => BuildSearch(),
            _ => null
        };
        if (_temporary != null) _pages.Children.Add(_temporary);
        RefreshRail();
    }

    private void Start()
    {
        if (_started) return;
        _started = true;
        TarkovData.LoadCached();
        _tasks = BuildTasks(); _pages.Children.Add(_tasks);
        _log.ReplayAll(); _raidMapKey = _log.LastSceneMapKey;
        var restored = MapPack.Find(_viewSettings.MapKey) ?? MapPack.Find("customs") ?? MapPack.Maps.First();
        SelectMap(restored.Key, false);
        _canvas.SetLayer(_viewSettings.Layer ?? "");
        RenderPanel(); ResizeWorkspace();
        StartTracking();
        RecordBounds();
        Ready = true;
        SyncMiniMap();
        // Let the map, controls and renderer initialize before the old updater retires the backup.
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            if (UpdateInstaller.AcknowledgeStartup(_arguments)) ShowToast("已更新到 v" + AppUpdate.DisplayVersion(AppUpdate.CurrentVersion));
            if (_offline) return;
            _ = CheckAtStartup();
            if (TarkovData.Schema < TarkovData.CurrentSchema || DateTime.Now - TarkovData.FetchedAt > TimeSpan.FromHours(24))
                _ = RefreshData();
        }, DispatcherPriority.Background);
    }

    private void SelectMap(string key, bool preferDefault = true)
    {
        var map = MapPack.Resolve(key, preferDefault);
        if (map == null || map.Key == CurrentMap?.Key) return;
        _canvas.SetMap(map, map.DisplayName);
        _canvas.Drawings = _drawings.For(map);
        RefreshPen();
        _canvas.SetLayer("");
        ApplyMap(false);
    }

    private void SwitchVariant()
    {
        if (_variantButton.Tag is not string key) return;
        var floor = _canvas.CurrentFloor;
        SelectMap(key, false);
        _canvas.ShowFloor(floor);
    }

    private void ApplyMap(bool keepView = true)
    {
        if (CurrentMap is not { } map) return;
        _canvas.HiddenTasks = DoneZones.TasksForMap(map.Data);
        // Reproject even if the data collection is unchanged (e.g. after calibration).
        _storyZoneSignature = "";
        List<MapMarker> Project(Dictionary<string, List<MapMarker>> source) =>
            source.GetValueOrDefault(map.Data)?.Select(m => m.Project(map)).ToList() ?? [];
        _canvas.Extracts = Project(TarkovData.Extracts);
        _canvas.Transits = Project(TarkovData.Transits);
        _canvas.BtrStops = Project(TarkovData.BtrStops);
        (_canvas.Doors, _canvas.Switches) = MapDoors.For(map);
        _state.MapName = map.DisplayName;
        var variant = map.VariantOf.Length > 0 ? map.VariantOf : MapPack.Maps.FirstOrDefault(m => m.VariantOf == map.Key)?.Key;
        _variantButton.IsVisible = variant != null;
        _variantButton.Tag = variant;
        _variantButton.Content = map.VariantOf.Length > 0 ? "切换 SVG" : "切换瓦片";
        RefreshTaskList();
        UpdatePlayerMarker();
        _canvas.InvalidateVisual();
        if (!keepView) _canvas.Fit();
        if (Ready && _state.Panel is Section.Layers or Section.Keys or Section.Items or Section.Maps or Section.Search) RenderPanel();
        _state.Data = TarkovData.Status;
        UpdateLocationStatus();
    }

    private void OnLogChange()
    {
        if (CurrentMap == null || _closed) return;
        RefreshTaskList(); _canvas.InvalidateVisual();
        if (_state.Panel == Section.Maps) RenderPanel();
    }

    private void OnMapViewChanged()
    {
        if (_canvas.Drawing) RefreshPen();
        if (Ready && CurrentMap != null && _state.Panel == Section.Layers) UpdateLayerSummary();
    }

    private async Task RefreshData()
    {
        if (_refreshing) return;
        _refreshing = true;
        _state.Data = "正在刷新地图数据…";
        try
        {
            var ok = await TarkovData.RefreshAsync();
            if (_closed) return;
            ApplyMap();
            if (_state.Panel == Section.Settings) ShowToast(ok ? "任务和地图数据已刷新" : TarkovData.Status);
        }
        finally
        {
            _refreshing = false;
            if (!_closed && _state.Panel == Section.Settings) RenderPanel();
        }
    }

    private void SaveViewSettings()
    {
        if (CurrentMap == null) return;
        MapViewSettings.Capture(_canvas, _canvas.OnlyActive, _taskFilter.Region == "any").Save();
    }
    private void RestoreWindow()
    {
        var values = (PlayerLocator.GetSetting("window") ?? "").Split(',');
        if (values.Length != 5 || !int.TryParse(values[0], out int x) || !int.TryParse(values[1], out int y) ||
            !int.TryParse(values[2], out int width) || !int.TryParse(values[3], out int height) || width < 200 || height < 200) return;
        var screen = Screens.ScreenFromPoint(new PixelPoint(x + 40, y + 40));
        if (screen == null || !screen.WorkingArea.Contains(new PixelPoint(x + 40, y + 40))) return;
        var area = screen.WorkingArea;
        Width = Math.Max(MinWidth, Math.Min(area.Width, width) / screen.Scaling);
        Height = Math.Max(MinHeight, Math.Min(area.Height, height) / screen.Scaling);
        Position = new PixelPoint(Math.Clamp(x, area.X, Math.Max(area.X, area.Right - 200)), Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - 100)));
        WindowStartupLocation = WindowStartupLocation.Manual;
        _normalBounds = $"{x},{y},{width},{height}";
        if (values[4] == "1") WindowState = WindowState.Maximized;
    }
    private void RecordBounds()
    {
        if (!IsVisible || WindowState != WindowState.Normal || Bounds.Width < 200 || Bounds.Height < 200) return;
        _normalBounds = $"{Position.X},{Position.Y},{Math.Round(Bounds.Width * RenderScaling)},{Math.Round(Bounds.Height * RenderScaling)}";
    }

    private void ShutdownWorkspace()
    {
        _closed = true;
        _drawings.Flush();
        CloseMiniMap();
        StopTracking(); _lifetime.Cancel();
        _toastTimer.Stop(); _searchTimer.Stop();
        if (_normalBounds.Length > 0) PlayerLocator.SetSetting("window", _normalBounds + (WindowState == WindowState.Maximized ? ",1" : ",0"));
        SaveViewSettings();
        DisposeTasks();
        CloseUpdates();
        _mobile.Dispose();
        _qr?.Dispose();
        _canvas.Dispose();
        foreach (var image in _icons.Values) image.Dispose();
    }

    private void WindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
        { if (_canvas.Drawing) SetDrawing(false); _search.Focus(); _search.SelectAll(); e.Handled = true; return; }
        if (e.Source is ComboBox { IsDropDownOpen: true } || (e.Source as Control)?.FindAncestorOfType<ComboBox>() is { IsDropDownOpen: true }) return;
        if (e.Key == Key.Escape)
        {
            if (_canvas.Drawing) { SetDrawing(false); e.Handled = true; return; }
            if (_state.Panel == Section.Tasks && !string.IsNullOrEmpty(_currentTaskId)) CloseTaskDetails();
            else OpenSection(Section.None);
            _canvas.Focus(); e.Handled = true; return;
        }
        if (e.Source is TextBox or ComboBox || (e.Source as Control)?.FindAncestorOfType<TextBox>() != null) return;
        if (DrawingKey(e)) { e.Handled = true; return; }
        if (e.KeyModifiers == KeyModifiers.Control && CurrentMap is { } map && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.D0 or Key.NumPad0)
        {
            if (e.Key is Key.D0 or Key.NumPad0) MapCalibration.Clear(map.Key);
            else MapCalibration.Nudge(map.Key, e.Key == Key.Left ? -2 : e.Key == Key.Right ? 2 : 0, e.Key == Key.Up ? -2 : e.Key == Key.Down ? 2 : 0);
            MapDoors.ClearCache(); MapMarkers.ClearCache(); MapLabels.ClearCache();
            var (dx, dy) = MapCalibration.Of(map.Key);
            ApplyMap();
            ShowToast($"地图标定偏移  {dx:0.#}, {dy:0.#}   ·   Ctrl+0 复位");
            e.Handled = true; return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.R: _canvas.Fit(); break;
            case Key.OemPlus: case Key.Add: _canvas.ZoomBy(1.25); break;
            case Key.OemMinus: case Key.Subtract: _canvas.ZoomBy(.8); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ShowToast(string text)
    {
        if (_closed) return;
        _toastText.Text = text; _toast.IsVisible = true;
        _toastTimer.Stop(); _toastTimer.Start();
    }
    private async void CopyText(string text)
    {
        try
        {
            if (Clipboard == null) throw new InvalidOperationException();
            await Clipboard.SetTextAsync(text);
            ShowToast("已复制  " + (text.Length > 60 ? text[..60] + "…" : text));
        }
        catch (Exception) { ShowToast("剪贴板暂不可用"); }
    }
    private void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        { ShowToast("链接地址无效"); return; }
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { ShowToast("无法打开链接  " + ex.Message); }
    }
}
