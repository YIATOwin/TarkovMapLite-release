using Avalonia.Controls;
using Av = Avalonia;

namespace TarkovMapLite;

/// <summary>
/// Public coordinates shared with the phone use the map's native viewBox. Pan, zoom and
/// the overlay all use the same device-independent viewport. Skia applies monitor scaling.
/// </summary>
internal sealed partial class MapCanvas : Control, IDisposable
{
    private MapProjection? _map;
    private string _layer = "";
    private double _zoom = 1;
    private PointF _pan;
    private PointF? _playerPosition;
    private string _playerMapKey = "";
    private int? _playerFloor;
    private PointF? _playerForward;
    private readonly PlayerPulse _pulse = new();

    public event Action<string>? FloorRequested;
    public event Action<string>? TaskRequested;
    public event Action<string>? CopyRequested;
    public event Action? ViewChanged;
    public MapProjection? Map => _map;
    public string CurrentLayer => _layer;
    public int CurrentFloor => _map?.Layers.FirstOrDefault(l => l.SvgLayer == _layer)?.Floor ?? 0;
    public double Zoom => _zoom;
    public double Scale => _map == null || WidthDip <= 0 || HeightDip <= 0 ? 1 :
        Math.Min(WidthDip / _map.ViewBoxWidth, HeightDip / _map.ViewBoxHeight) * _zoom;
    private float WidthDip => (float)Bounds.Width;
    private float HeightDip => (float)Bounds.Height;
    private PointF Origin => _map == null ? default : new(
        (float)((WidthDip - _map.ViewBoxWidth * Scale) / 2) + _pan.X,
        (float)((HeightDip - _map.ViewBoxHeight * Scale) / 2) + _pan.Y);
    public IReadOnlyList<ZoneShape> ProjectedZones => _projected;

    public bool OnlyActive { get; set; }
    public bool ShowStory { get; set; }
    public TaskLog? Log { get; set; }
    public bool ShowZones { get; set; } = true;

    private List<ZoneShape> _zones = new();
    private List<ZoneShape> _projected = new();

    /// <summary>
    /// 当前地图上所有区域（世界坐标，来自 TarkovData）。
    /// 赋值时按当前地图投影一次，绘制只用 <c>_projected</c>。
    /// </summary>
    public List<ZoneShape> Zones
    {
        get => _zones;
        set
        {
            _zones = value ?? new List<ZoneShape>();
            ProjectZones();
            InvalidateVisual();
        }
    }

    /// <summary>把世界坐标的区域投影到当前地图的像素空间；切图时重算。</summary>
    private void ProjectZones()
    {
        _taskHits.Clear();
        _projected = _map == null
            ? new List<ZoneShape>()
            : _zones.Select(z => z.Project(_map)).ToList();
    }

    /// <summary>选中任务所需物品的候选刷新点（图片像素坐标）。</summary>
    public List<PointF> SpawnPoints { get; set; } = new();
    public Dictionary<PointF, string?> SpawnPointLayers { get; set; } = new();

    /// <summary>
    /// 在这张图上"已经做完"的任务：区域和点位都不再画（任务列表右键切换）。
    /// 由主窗口按当前地图从 DoneZones 取。
    /// </summary>
    public HashSet<string> HiddenTasks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>只显示这个任务的区域；null 表示显示所有符合条件的任务。</summary>
    public string? SelectedTaskId { get; set; }

    /// <summary>是否显示撤离点 / 转移点。</summary>
    public bool ShowExtracts { get; set; } = true;

    /// <summary>是否显示地名（Big Red / Dorms / Sawmill …）。</summary>
    public bool ShowLabels { get; set; }

    /// <summary>
    /// 是否显示 BTR 停车点。默认关：它和地名大量重叠（森林的「锯木厂」就是 Sawmill），
    /// 只有在真的在坐 BTR 时才需要打开。
    /// </summary>
    public bool ShowBtr { get; set; }

    /// <summary>静态图层开关：容器 / 散落物资 / 出生点 / 危险区 / 固定武器。</summary>
    public bool ShowContainers { get; set; }
    /// <summary>被隐藏的容器类型（在「图层」菜单里取消勾选）。</summary>
    public HashSet<string> HiddenContainerKinds { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>被隐藏的散落物资分类（LootKinds 的位值）。</summary>
    public HashSet<int> HiddenLootKinds { get; } = new();
    public bool ShowLoot { get; set; }
    public bool ShowSpawns { get; set; }
    public bool ShowHazards { get; set; }
    public bool ShowStatics { get; set; }

    public List<MapMarker> Extracts { get; set; } = new();
    public List<MapMarker> Transits { get; set; } = new();

    /// <summary>BTR 停车点（图片像素坐标，由主窗口按当前地图投影）。</summary>
    public List<MapMarker> BtrStops { get; set; } = new();

    /// <summary>需要钥匙的门（图片像素坐标）。默认关：和任务区域叠在一起会很花。</summary>
    public bool ShowDoors { get; set; }
    public List<DoorMarker> Doors { get; set; } = new();

    /// <summary>闸点（拉杆/按钮/控制台）。默认关。</summary>
    public bool ShowSwitches { get; set; }
    public List<SwitchMarker> Switches { get; set; } = new();

    public PointF? PlayerPosition
    {
        get => _playerPosition;
        set { if (_playerPosition != value) { _playerPosition = value; PositionChanged(); } }
    }
    public string PlayerMapKey
    {
        get => _playerMapKey;
        set { if (_playerMapKey != value) { _playerMapKey = value; PositionChanged(); } }
    }
    public int? PlayerFloor
    {
        get => _playerFloor;
        set { if (_playerFloor != value) { _playerFloor = value; PositionChanged(); } }
    }
    public PointF? PlayerForward
    {
        get => _playerForward;
        set { if (_playerForward != value) { _playerForward = value; InvalidateVisual(); } }
    }
    private bool SameMap => _map != null && PlayerPosition.HasValue &&
        string.Equals(PlayerMapKey, _map.Key, StringComparison.OrdinalIgnoreCase);

    public MapCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        LogicalChildren.Add(_pulse);
        VisualChildren.Add(_pulse);
        _animation.Tick += (_, _) => AnimationTick();
    }

    private void PositionChanged()
    {
        if (_oldScene == null) _taskHits.Clear();
        InvalidateArrange();
        InvalidateVisual();
    }

    public void SetMap(MapProjection? map, string displayName)
    {
        CancelStroke();
        Drawings = null;
        StopAnimation();
        _painted = false;
        _map = map;
        _layer = "";
        _pan = default;
        _zoom = 1;
        _hoverDoor = null;
        _hoverFloor = null;
        _editorDrag = -1;
        _dragging = false;
        _pressedDoor = null;
        _pressedTask = null;
        _tiles.RetainMap(map);
        ProjectZones();
        PositionChanged();
    }

    public void SetLayer(string layer)
    {
        var target = string.IsNullOrEmpty(layer) ? "" : _map?.Layers.FirstOrDefault(l =>
            string.Equals(l.SvgLayer, layer, StringComparison.OrdinalIgnoreCase))?.SvgLayer;
        if (target == null || target == _layer) return;
        CancelStroke();
        ChangeFloor(target);
        PositionChanged();
        ViewChanged?.Invoke();
    }

    public bool ShowFloor(int floor)
    {
        if (_map == null) return false;
        var key = floor == 0 ? "" : _map.Layers.FirstOrDefault(l => l.Floor == floor)?.SvgLayer;
        if (key == null) return false;
        SetLayer(key);
        return true;
    }

    public static int FloorOfLayerName(string name) => MapFloors.NumberOfLayer("", name);
    public static string FloorLabel(string name) => name switch
    {
        "2nd Floor" => "2 层",
        "3rd Floor" => "3 层",
        "4th Floor" => "4 层",
        "5th Floor" => "5 层",
        "Underground" => "地下",
        "Bunkers" => "地堡",
        "Tunnels" => "隧道",
        "Garage" => "车库",
        "Ground Level" => "地面",
        _ => name,
    };

    public void Fit()
    {
        CancelStroke();
        StopAnimation();
        _zoom = 1;
        _pan = default;
        PositionChanged();
        ViewChanged?.Invoke();
    }

    public void ZoomBy(double factor, Point? anchor = null)
    {
        if (_map == null || InStroke || !double.IsFinite(factor)) return;
        var next = Math.Clamp(_zoom * factor, 1, 12);
        if (Math.Abs(next - _zoom) < 1e-9) return;
        // Scale around the cursor, keeping the point below it invariant.
        var ratio = (float)(next / _zoom);
        var x = (anchor?.X ?? WidthDip / 2) - WidthDip / 2;
        var y = (anchor?.Y ?? HeightDip / 2) - HeightDip / 2;
        _pan = next == 1 ? default : new(x - (x - _pan.X) * ratio, y - (y - _pan.Y) * ratio);
        _zoom = next;
        StopTransition();
        PositionChanged();
        ViewChanged?.Invoke();
    }

    public void FocusWorld(PointF world, double zoom = 4.5)
    {
        if (_map == null) return;
        CancelStroke();
        var (u, v) = MapPack.ToImage(_map, world.X, world.Y);
        StopTransition();
        _zoom = Math.Clamp(zoom, 1, 12);
        _pan = new((float)((_map.ViewBoxWidth / 2 - u) * Scale), (float)((_map.ViewBoxHeight / 2 - v) * Scale));
        Flash(world);
        PositionChanged();
        ViewChanged?.Invoke();
    }

    public bool CenterPlayer()
    {
        if (!SameMap || PlayerPosition is not { } p) return false;
        var world = MapPack.FromImage(_map!, p.X, p.Y);
        if (PlayerFloor is { } floor) ShowFloor(floor);
        FocusWorld(new((float)world.X, (float)world.Z), Math.Max(2.5, _zoom));
        return true;
    }

    protected override Av.Size MeasureOverride(Av.Size available)
    {
        _pulse.Measure(new Av.Size(PlayerPulse.SizeDip, PlayerPulse.SizeDip));
        return default;
    }

    protected override Av.Size ArrangeOverride(Av.Size finalSize)
    {
        const int size = PlayerPulse.SizeDip;
        var xy = PlayerPosition.GetValueOrDefault();
        var x = Origin.X + xy.X * Scale;
        var y = Origin.Y + xy.Y * Scale;
        var visible = SameMap && x > -size / 2 && x < finalSize.Width + size / 2 &&
                      y > -size / 2 && y < finalSize.Height + size / 2;
        _pulse.ShowAt(visible, PlayerFloor != null && PlayerFloor != CurrentFloor);
        _pulse.Arrange(new Av.Rect(visible ? x - size / 2 : -size, visible ? y - size / 2 : -size, size, size));
        return finalSize;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        CancelStroke();
        StopTransition();
        if (_zoom == 1) _pan = default;
        else if (_map != null && e.PreviousSize.Width > 0 && e.PreviousSize.Height > 0)
        {
            var before = Math.Min(e.PreviousSize.Width / _map.ViewBoxWidth, e.PreviousSize.Height / _map.ViewBoxHeight);
            var after = Math.Min(e.NewSize.Width / _map.ViewBoxWidth, e.NewSize.Height / _map.ViewBoxHeight);
            if (after > 0) _pan = new((float)(_pan.X * after / before), (float)(_pan.Y * after / before));
        }
        PositionChanged();
    }

    protected override void OnDetachedFromVisualTree(Av.VisualTreeAttachmentEventArgs e)
    {
        Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    public void Dispose()
    {
        CancelStroke();
        StopAnimation();
        _pulse.ShowAt(false, false);
        _tiles.Dispose();
        _painted = false;
    }
}
