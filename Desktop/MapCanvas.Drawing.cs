using Avalonia.Input;
using SkiaSharp;

namespace TarkovMapLite;

internal static class DrawingRenderer
{
    private static readonly SKColor[] Colors = PenLine.Palette.Select(SKColor.Parse).ToArray();

    internal static void Draw(SKCanvas canvas, DrawingSnapshot? snapshot, int floor, SKRect area, float scale,
        IReadOnlyList<float>? preview = null, int color = 0)
    {
        if (snapshot?.Lines.Length is not > 0 && preview == null) return;
        canvas.Save();
        canvas.ClipRect(area);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var path = new SKPath();
        void Line(IReadOnlyList<float> coords, int index, float opacity)
        {
            if (coords.Count < 2) return;
            path.Rewind();
            SKPoint At(int i) => new(area.Left + coords[i] * scale, area.Top + coords[i + 1] * scale);
            path.MoveTo(At(0));
            for (var i = 2; i < coords.Count - 2; i += 2)
            {
                var p = At(i);
                var q = At(i + 2);
                path.QuadTo(p, new((p.X + q.X) / 2, (p.Y + q.Y) / 2));
            }
            path.LineTo(At(coords.Count - 2));
            paint.Color = new SKColor(12, 17, 21, (byte)(170 * opacity));
            paint.StrokeWidth = 5;
            canvas.DrawPath(path, paint);
            paint.Color = Colors[index].WithAlpha((byte)(255 * opacity));
            paint.StrokeWidth = 3;
            canvas.DrawPath(path, paint);
        }

        if (snapshot != null)
        {
            foreach (var s in snapshot.Lines)
                if (s.Floor != floor) Line(s.Points, s.Color, MarkerFloors.OtherFloorOpacity);
            foreach (var s in snapshot.Lines)
                if (s.Floor == floor) Line(s.Points, s.Color, 1);
        }
        if (preview != null) Line(preview, color, 1);
        canvas.Restore();
    }
}

internal sealed partial class MapCanvas
{
    private static readonly Cursor PenCursor = new(StandardCursorType.Cross);
    private readonly List<float> _stroke = [];
    private IPointer? _pen;
    private int _strokeColor;
    internal int PenColor { get; set; }
    internal DrawingPage? Drawings { get; set; }
    internal bool Drawing => !EditorEnabled && Drawings is { Editing: true, Visible: true };
    internal bool InStroke => _pen != null;

    internal void RefreshDrawing()
    {
        if (!Drawing) CancelStroke();
        if (Drawing) _hoverDoor = null;
        StopTransition();
        Cursor = Drawing ? PenCursor : Cursor.Default;
        InvalidateVisual();
    }

    internal void CancelStroke()
    {
        if (_pen == null) return;
        var pointer = _pen;
        _pen = null;
        _stroke.Clear();
        if (pointer.Captured == this) pointer.Capture(null);
        InvalidateVisual();
    }

    private void BeginStroke(IPointer pointer, PointF p)
    {
        if (_map == null) return;
        var origin = Origin;
        if (p.X < origin.X || p.Y < origin.Y || p.X > origin.X + _map.ViewBoxWidth * Scale ||
            p.Y > origin.Y + _map.ViewBoxHeight * Scale) return;
        StopTransition();
        _hoverDoor = null;
        _hoverFloor = null;
        _pen = pointer;
        _strokeColor = PenColor;
        Cursor = PenCursor;
        pointer.Capture(this);
        ExtendStroke(p);
    }

    private void ExtendStroke(PointF p, bool last = false)
    {
        if (_map == null) return;
        var origin = Origin;
        var scale = (float)Scale;
        var x = Math.Clamp((p.X - origin.X) / scale, 0, (float)_map.ViewBoxWidth);
        var y = Math.Clamp((p.Y - origin.Y) / scale, 0, (float)_map.ViewBoxHeight);
        if (_stroke.Count > 0)
        {
            var dx = (_stroke[^2] - x) * scale;
            var dy = (_stroke[^1] - y) * scale;
            if (dx * dx + dy * dy < (last ? .01f : 4f)) return;
        }
        if (_stroke.Count >= PenLine.MaxValues)
        {
            // Decimate a long uninterrupted line instead of cutting off its tail.
            for (int i = 0; i < _stroke.Count; i += 4)
            {
                _stroke[i / 2] = _stroke[i];
                _stroke[i / 2 + 1] = _stroke[i + 1];
            }
            _stroke.RemoveRange(_stroke.Count / 2, _stroke.Count / 2);
        }
        _stroke.Add(x);
        _stroke.Add(y);
        InvalidateVisual();
    }

    private void FinishStroke(PointF point)
    {
        ExtendStroke(point, true);
        var line = new PenLine(CurrentFloor, _strokeColor, _stroke.ToArray());
        CancelStroke();
        if (_map != null && Drawing) Drawings!.Add(_map, line);
    }
}
