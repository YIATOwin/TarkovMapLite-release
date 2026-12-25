using Avalonia.Input;

namespace TarkovMapLite;

internal sealed partial class MapCanvas
{
    internal sealed record EditorArea(string Map, int Floor, PointF[] WorldPoints);
    internal bool EditorEnabled { get; set; }
    internal List<EditorArea> EditorZones { get; set; } = [];
    internal int EditorSelectedIndex { get; set; } = -1;
    internal event Action<int, PointF>? EditorMoved;
    internal event Action<PointF>? EditorAdd;
    private int _editorDrag = -1;

    private bool _dragging, _dragMoved;
    private PointF _dragStart, _panStart, _mouse;
    private DoorMarker? _hoverDoor, _pressedDoor;
    private string? _pressedTask;
    private string? _hoverFloor;
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    internal PointF WorldAt(PointF point)
    {
        if (_map == null) return default;
        var origin = Origin;
        var world = MapPack.FromImage(_map, (point.X - origin.X) / Scale, (point.Y - origin.Y) / Scale);
        return new((float)world.X, (float)world.Z);
    }

    internal PointF ScreenAt(PointF world)
    {
        if (_map == null) return default;
        var origin = Origin;
        var (x, y) = MapPack.ToImage(_map, world.X, world.Y);
        return new(origin.X + (float)(x * Scale), origin.Y + (float)(y * Scale));
    }

    private DoorMarker? DoorAt(PointF point)
    {
        if (_map == null || !ShowDoors) return null;
        var origin = Origin;
        var scale = (float)Scale;
        var distance = 16f * 16f;
        DoorMarker? hit = null;
        foreach (var door in Doors)
        {
            var x = origin.X + door.Screen.X * scale - point.X;
            var y = origin.Y + door.Screen.Y * scale - point.Y;
            if (x * x + y * y >= distance) continue;
            hit = door;
            distance = x * x + y * y;
        }
        return hit;
    }

    internal int EditorHit(PointF point)
    {
        var found = -1;
        if (!EditorEnabled || _map == null) return found;
        var best = 18f * 18f;
        for (var i = 0; i < EditorZones.Count; i++)
        {
            var z = EditorZones[i];
            if (MapPack.Find(z.Map)?.Data != _map.Data || z.WorldPoints.Length == 0) continue;
            var p = ScreenAt(new(z.WorldPoints.Average(v => v.X), z.WorldPoints.Average(v => v.Y)));
            var x = p.X - point.X;
            var y = p.Y - point.Y;
            var distance = x * x + y * y;
            if (distance < best) { best = distance; found = i; }
        }
        return found;
    }

    private PointF PositionOf(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        return new((float)p.X, (float)p.Y);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y == 0 || _map == null) return;
        ZoomBy(Math.Pow(1.15, Math.Clamp(e.Delta.Y, -5, 5)), Point.Round(PositionOf(e)));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_map == null) return;
        var p = PositionOf(e);
        var key = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (InStroke || _dragging) { e.Handled = true; return; }
        if (key == PointerUpdateKind.RightButtonPressed && EditorEnabled)
        {
            EditorAdd?.Invoke(WorldAt(p));
            e.Handled = true;
            return;
        }
        if (key is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.MiddleButtonPressed)
            && !(Drawing && key == PointerUpdateKind.RightButtonPressed)) return;
        Focus();
        e.Handled = true;
        var left = key == PointerUpdateKind.LeftButtonPressed;
        if (left && FloorAt(p) is { } requested)
        {
            if (FloorRequested == null) SetLayer(requested);
            else FloorRequested.Invoke(requested);
            return;
        }
        if (left && Drawing)
        {
            BeginStroke(e.Pointer, p);
            return;
        }
        var index = left ? EditorHit(p) : -1;
        if (index >= 0)
        {
            _editorDrag = EditorSelectedIndex = index;
            InvalidateVisual();
        }
        else
        {
            if (left && e.ClickCount == 2) { Fit(); return; }
            _pressedDoor = left ? DoorAt(p) : null;
            _pressedTask = left && _pressedDoor == null && !EditorEnabled ? TaskAt(p) : null;
            _dragging = true;
            _dragMoved = false;
            _dragStart = p;
            _panStart = _pan;
        }
        e.Pointer.Capture(this);
        Cursor = PanCursor;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = _mouse = PositionOf(e);
        if (InStroke)
        {
            if (e.Pointer == _pen) ExtendStroke(point);
            e.Handled = true;
            return;
        }
        if (_editorDrag >= 0)
        {
            EditorMoved?.Invoke(_editorDrag, WorldAt(point));
            InvalidateVisual();
            return;
        }
        if (_dragging)
        {
            var dx = point.X - _dragStart.X;
            var dy = point.Y - _dragStart.Y;
            if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
            StopTransition();
            _dragMoved = true;
            _pan = new(_panStart.X + dx, _panStart.Y + dy);
            _hoverDoor = null;
            PositionChanged();
            return;
        }
        var floor = FloorAt(point);
        var door = floor == null && !Drawing ? DoorAt(point) : null;
        if (floor != _hoverFloor || !ReferenceEquals(_hoverDoor, door))
        {
            _hoverFloor = floor;
            _hoverDoor = door;
            InvalidateVisual();
        }
        Cursor = Drawing && floor == null ? PenCursor :
            floor != null || door != null || (!EditorEnabled && TaskRequested != null && TaskAt(point) != null)
            ? HandCursor : Cursor.Default;
    }

    private void EndCapture()
    {
        _dragging = false;
        _editorDrag = -1;
        _pressedDoor = null;
        _pressedTask = null;
        Cursor = _hoverDoor != null || _hoverFloor != null ? HandCursor : Drawing ? PenCursor : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (InStroke)
        {
            if (e.Pointer == _pen && e.InitialPressMouseButton == MouseButton.Left) FinishStroke(PositionOf(e));
            e.Handled = true;
            return;
        }
        if (!_dragging && _editorDrag < 0) return;
        var p = PositionOf(e);
        var click = _dragging && !_dragMoved && Math.Abs(p.X - _dragStart.X) + Math.Abs(p.Y - _dragStart.Y) < 3;
        var copy = click ? _pressedDoor?.KeyName : null;
        var task = click && _pressedTask != null && TaskAt(p) == _pressedTask ? _pressedTask : null;
        EndCapture();
        e.Pointer.Capture(null);
        e.Handled = true;
        if (!string.IsNullOrEmpty(copy)) CopyRequested?.Invoke(copy);
        else if (task != null) TaskRequested?.Invoke(task);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (_pen == e.Pointer) CancelStroke();
        EndCapture();
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverDoor == null && _hoverFloor == null) return;
        _hoverDoor = null;
        _hoverFloor = null;
        if (!_dragging && _editorDrag < 0) Cursor = Cursor.Default;
        InvalidateVisual();
    }
}
