using Avalonia.Controls;
using Avalonia.Threading;
using SkiaSharp;
using static TarkovMapLite.MapRenderArt;
using Av = Avalonia;

namespace TarkovMapLite;

internal sealed partial class MapCanvas
{
    /// <summary>Only the 94 DIP pulse is invalidated while the map is idle.</summary>
    private sealed class PlayerPulse : Control
    {
        public const int SizeDip = 94;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
        private bool _faint;
        private long _start;
        public PlayerPulse()
        {
            IsHitTestVisible = false;
            _timer.Tick += (_, _) =>
            {
                if (IsEffectivelyVisible && VisualRoot is not Window { WindowState: WindowState.Minimized })
                    InvalidateVisual();
            };
        }

        public void ShowAt(bool visible, bool faint)
        {
            _faint = faint;
            if (!visible) _timer.Stop();
            else if (!_timer.IsEnabled)
            {
                _start = Environment.TickCount64;
                _timer.Start();
            }
        }

        public override void Render(Av.Media.DrawingContext context)
        {
            if (!_timer.IsEnabled) return;
            var phase = ((Environment.TickCount64 - _start) % 1500) / 1500d;
            var radius = 22 + 20 * phase;
            var alpha = (byte)Math.Round((_faint ? 50 : 140) * Math.Pow(1 - phase, 1.3));
            var center = new Av.Point(SizeDip / 2d, SizeDip / 2d);
            void Ring(Color color, byte a, double thickness)
            {
                var brush = new Av.Media.SolidColorBrush(Av.Media.Color.FromArgb(a, color.R, color.G, color.B));
                context.DrawEllipse(null, new Av.Media.Pen(brush, thickness), center, radius, radius);
            }
            Ring(UiTokens.PlayerOutline, (byte)(alpha / 2), 3.5);
            Ring(UiTokens.PlayerMarker, alpha, 1.7);
        }
    }

    private void DrawPlayer(SKCanvas g)
    {
        if (!SameMap || PlayerPosition is not { } p) return;
        var x = Origin.X + p.X * (float)Scale;
        var y = Origin.Y + p.Y * (float)Scale;
        if (x < -48 || x > WidthDip + 48 || y < -48 || y > HeightDip + 48) return;
        var opacity = PlayerFloor.HasValue && PlayerFloor != CurrentFloor ? MarkerFloors.OtherFloorOpacity : 1;
        using var guide = Stroke(UiTokens.PlayerGuide, 1, .16f * opacity);
        if (y > 32) g.DrawLine(x, 0, x, y - 32, guide);
        if (y < HeightDip - 32) g.DrawLine(x, y + 32, x, HeightDip, guide);
        if (x > 32) g.DrawLine(0, y, x - 32, y, guide);
        if (x < WidthDip - 32) g.DrawLine(x + 32, y, WidthDip, y, guide);
        guide.Color = Ink(UiTokens.PlayerGuide, .33f * opacity);
        g.DrawRoundRect(SKRect.Create(x - 32, y - 32, 64, 64), 5, 5, guide);

        DrawPlayerArrow(g, x, y, PlayerForward, opacity);
    }

    internal static void DrawPlayerArrow(SKCanvas g, float x, float y, PointF? forward, float opacity = 1)
    {
        var f = forward ?? new PointF(0, -1);
        var length = MathF.Sqrt(f.X * f.X + f.Y * f.Y);
        f = length > 1e-4 ? new(f.X / length, f.Y / length) : new(0, -1);
        SKPoint At(float front, float right) => new(x + f.X * front - f.Y * right, y + f.Y * front + f.X * right);
        var tip = At(21.6f, 0);
        var left = At(-8.4f, 9.6f);
        var right = At(-8.4f, -9.6f);
        var tail = At(-20.4f, 0);
        using var arrow = Polygon([tip, left, tail, right]);
        using var wing = Polygon([left, tail, right]);
        using var dark = Stroke(UiTokens.PlayerOutline, 5.6f, opacity);
        using var bright = Stroke(UiTokens.PlayerEdge, 2.8f, opacity);
        using var cyan = Fill(UiTokens.PlayerMarker, opacity);
        using var fin = Fill(UiTokens.PlayerTail, opacity);
        g.DrawPath(arrow, dark);
        g.DrawPath(arrow, bright);
        g.DrawPath(arrow, cyan);
        g.DrawPath(wing, fin);
        bright.StrokeWidth = 1;
        bright.Color = Ink(UiTokens.PlayerEdge, .45f * opacity);
        g.DrawLine(tip, tail, bright);
        g.DrawLine(left, right, bright);
    }

    // Paint and hit-testing consume the same rectangles, including at fractional DPI.
    internal IEnumerable<(string Layer, string Label, int Floor, RectangleF Box)> FloorButtons()
    {
        if (_map == null || _map.Layers.Count == 0) yield break;
        var entries = _map.Layers.Where(l => !string.IsNullOrWhiteSpace(l.SvgLayer))
            .Select(l => (l.SvgLayer, Label: FloorLabel(l.Name), l.Floor))
            .Append(("", _map.BaseLabel, 0)).OrderByDescending(l => l.Item3).ToArray();
        var reserve = EditorEnabled ? 18 : 198;
        var available = Math.Max(1, HeightDip - 28 - reserve);
        var width = _map.BaseLayer == null ? 34 : 74;
        // Keep decks in descending order, reading down each column. Leave the zoom controls clear.
        var columns = entries.Length * 24 > available && entries.Length > 8 ? 2 : 1;
        var rows = (entries.Length + columns - 1) / columns;
        var step = Math.Min(36, available / rows);
        var top = Math.Max(16, Math.Min((HeightDip - step * rows) / 2, HeightDip - step * rows - reserve));
        for (var i = 0; i < entries.Length; ++i)
        {
            var (key, text, floor) = entries[i];
            var x = WidthDip - 22 - width - (columns - 1 - i / rows) * (width + 6);
            yield return (key, text, floor, new(x, top + i % rows * step, width, step - 2));
        }
    }

    internal string? FloorAt(PointF p)
    {
        if (p.X < WidthDip - (_map?.BaseLayer == null ? 60 : 180) || p.X > WidthDip - 18) return null;
        foreach (var (layer, _, _, box) in FloorButtons())
            if (RectangleF.Inflate(box, 1, 1).Contains(p)) return layer;
        return null;
    }

    private List<RectangleF> ReservedAreas()
    {
        var areas = new List<RectangleF> { new(10, HeightDip - 106, 70, 94) };
        if (!EditorEnabled) areas.Add(new(WidthDip - 62, HeightDip - 186, 46, 170));
        foreach (var (_, _, _, box) in FloorButtons()) areas.Add(RectangleF.Inflate(box, 5, 5));
        return areas;
    }

    private void DrawFloors(SKCanvas g)
    {
        if (_map == null || _map.Layers.Count == 0) return;
        var entries = FloorButtons().ToArray();
        using var label = Text(12, true);
        using var cell = Fill(Color.FromArgb(244, 21, 27, 32));
        var rail = new SKRect(entries[0].Box.Left - 4, entries[0].Box.Top - 4,
            entries[^1].Box.Right + 4, entries[^1].Box.Bottom + 4);
        g.DrawRoundRect(rail, 10, 10, cell);
        foreach (var (key, text, floor, box) in entries)
        {
            var active = key == _layer;
            var midX = box.Left + box.Width / 2;
            var midY = box.Top + box.Height / 2;
            if (active || key == _hoverFloor)
            {
                cell.Color = active ? new SKColor(229, 184, 120) : new SKColor(45, 56, 65);
                g.DrawRoundRect(SKRect.Create(box.X, box.Y, box.Width, box.Height), 7, 7, cell);
            }
            label.Color = active ? new SKColor(24, 27, 29) : new SKColor(219, 226, 229);
            label.TextSize = box.Width < 40 && text.Length > 2 && !text.Contains(' ') ? 10.5f : 12;
            CenterText(g, text, midX, midY, label);
            if (SameMap && PlayerFloor == floor)
            {
                cell.Color = Ink(UiTokens.PlayerOutline);
                g.DrawCircle(box.Left - 4, midY, 5.8f, cell);
                cell.Color = Ink(UiTokens.PlayerMarker);
                g.DrawCircle(box.Left - 4, midY, 3.6f, cell);
            }
        }
    }

    private void DrawAxes(SKCanvas g)
    {
        var origin = ScreenAt(default);
        using var line = Stroke(UiTokens.PlayerOutline, 1.7f);
        using var label = Text(10.5f, true);
        using var back = Fill(Color.FromArgb(221, 19, 25, 30));
        var cx = 45f;
        var cy = HeightDip - 72;
        void Axis(PointF projected, string name, SKColor color)
        {
            var dx = projected.X - origin.X;
            var dy = projected.Y - origin.Y;
            var len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < .001f) return;
            dx /= len; dy /= len;
            var x = cx + dx * 17;
            var y = cy + dy * 17;
            line.Color = label.Color = color;
            g.DrawLine(cx, cy, x, y, line);
            g.DrawLine(x, y, x - dx * 5 + dy * 3, y - dy * 5 - dx * 3, line);
            g.DrawLine(x, y, x - dx * 5 - dy * 3, y - dy * 5 + dx * 3, line);
            CenterText(g, name, x + dx * 8, y + dy * 8, label);
        }
        g.DrawCircle(cx, cy, 32, back);
        Axis(ScreenAt(new(10, 0)), "X", new(242, 136, 124));
        Axis(ScreenAt(new(0, 10)), "Z", new(121, 186, 245));
        var text = $"{Zoom:0.##}×";
        if (text.Length > 7) return;
        label.Color = Ink(UiTokens.TextMain);
        var w = label.MeasureText(text) + 16;
        g.DrawRoundRect(SKRect.Create(cx - w / 2, cy + 36, w, 20), 7, 7, back);
        CenterText(g, text, cx, cy + 46, label);
    }

    private void DrawDoorTip(SKCanvas g)
    {
        if (!ShowDoors || _hoverDoor == null) return;
        var text = "钥匙 · " + _hoverDoor.KeyName;
        const string hint = "点击复制钥匙名";
        using var title = Text(13, true);
        using var note = Text(11);
        using var plate = Fill(Color.FromArgb(247, 20, 25, 29));
        var w = Math.Max(title.MeasureText(text), note.MeasureText(hint)) + 24;
        var x = _mouse.X + w + 16 > WidthDip ? _mouse.X - w - 12 : _mouse.X + 12;
        var y = _mouse.Y + 74 > HeightDip ? _mouse.Y - 70 : _mouse.Y + 12;
        x = Math.Max(4, x);
        y = Math.Max(4, y);
        g.DrawRoundRect(SKRect.Create(x, y, w, 56), 9, 9, plate);
        title.Color = new(229, 184, 120);
        g.DrawText(text, x + 12, y + 22, title);
        note.Color = Ink(UiTokens.TextDim);
        g.DrawText(hint, x + 12, y + 42, note);
    }

    private void DrawEditor(SKCanvas g)
    {
        if (!EditorEnabled || _map == null) return;
        using var label = Text(12, true);
        using var pen = Stroke(UiTokens.StoryMarker, 1.5f);
        using var dot = Fill(UiTokens.StoryMarker);
        for (var i = 0; i < EditorZones.Count; ++i)
        {
            var zone = EditorZones[i];
            if (MapPack.Find(zone.Map)?.Data != _map.Data || zone.WorldPoints.Length < 3) continue;
            var alpha = zone.Floor == CurrentFloor ? 1 : MarkerFloors.OtherFloorOpacity;
            var points = zone.WorldPoints.Select(ScreenAt).ToArray();
            using var path = Polygon(points.Select(p => new SKPoint(p.X, p.Y)));
            pen.Color = Ink(UiTokens.StoryMarker, alpha);
            pen.StrokeWidth = i == EditorSelectedIndex ? 3 : 1.5f;
            dot.Color = Ink(UiTokens.StoryMarker, .24f * alpha);
            g.DrawPath(path, dot);
            g.DrawPath(path, pen);
            var x = points.Average(p => p.X);
            var y = points.Average(p => p.Y);
            dot.Color = pen.Color;
            g.DrawCircle(x, y, 10, dot);
            label.Color = Ink(Color.White, alpha);
            CenterText(g, (i + 1).ToString(), x, y, label);
        }
    }
}
