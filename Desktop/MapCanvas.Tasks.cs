using SkiaSharp;
using static TarkovMapLite.MapRenderArt;

namespace TarkovMapLite;

internal sealed partial class MapCanvas
{
    // Use the labels and badges actually placed by collision resolution. Re-evaluate
    // visibility on click, in case a filter was changed before the next frame.
    private readonly List<(ZoneShape Zone, RectangleF Box)> _taskHits = [];

    internal string? TaskAt(PointF point)
    {
        if (!ShowZones || _map == null || _projected.Count == 0) return null;
        for (var i = _taskHits.Count - 1; i >= 0; i--)
        {
            var (zone, box) = _taskHits[i];
            if (box.Contains(point) && IsZoneVisible(zone, Log?.StateOf(zone.TaskId) ?? TaskState.None))
                return zone.TaskId;
        }
        return HitZoneAt(point, true)?.TaskId;
    }

    public ZoneShape? ZoneAt(Point screen) => HitZoneAt(screen, false);

    /// <summary>Choose the smallest containing zone in map space, without allocating screen polygons.</summary>
    private ZoneShape? HitZoneAt(PointF screen, bool visibleOnly)
    {
        if (_map == null) return null;
        var origin = Origin;
        var x = (float)((screen.X - origin.X) / Scale);
        var y = (float)((screen.Y - origin.Y) / Scale);
        ZoneShape? best = null;
        var bestArea = float.MaxValue;
        foreach (var z in _projected)
        {
            if (!z.Bounds.Contains(x, y) || z.Points.Length < 3) continue;
            if (visibleOnly && !IsZoneVisible(z, Log?.StateOf(z.TaskId) ?? TaskState.None)) continue;
            var area = Math.Abs(z.Bounds.Width * z.Bounds.Height);
            if (area >= bestArea) continue;
            var inside = false;
            var previous = z.Points[^1];
            foreach (var p in z.Points)
            {
                if ((p.Y > y) != (previous.Y > y) &&
                    x < (previous.X - p.X) * (y - p.Y) / (previous.Y - p.Y) + p.X)
                    inside = !inside;
                previous = p;
            }
            if (inside) { best = z; bestArea = area; }
        }
        return best;
    }

    private bool IsZoneVisible(ZoneShape zone, TaskState state)
    {
        if (HiddenTasks.Contains(zone.TaskId)) return false;
        if (SelectedTaskId != null && !string.Equals(zone.TaskId, SelectedTaskId, StringComparison.OrdinalIgnoreCase))
            return false;
        return zone.IsStory ? ShowStory : SelectedTaskId != null || !OnlyActive || state == TaskState.Started;
    }

    private static Color TaskColor(bool story, TaskState state) => story ? UiTokens.StoryMarker : state switch
    {
        TaskState.Started => Color.FromArgb(76, 154, 255),
        TaskState.Finished => UiTokens.Ok,
        TaskState.Failed => UiTokens.Danger,
        _ => Color.FromArgb(150, 150, 160),
    };

    private void DrawTasks(SKCanvas g, float scale, PointF origin)
    {
        var floor = CurrentFloor;
        var groups = _projected.GroupBy(z => z.TaskId).Select(group =>
            (Zones: group, First: group.First(), State: Log?.StateOf(group.Key) ?? TaskState.None))
            .Where(entry => IsZoneVisible(entry.First, entry.State))
            .OrderByDescending(entry => entry.First.TaskId == SelectedTaskId)
            .ThenByDescending(entry => entry.State == TaskState.Started)
            .Select(entry => (entry.Zones, entry.First, entry.State,
                Color: TaskColor(entry.First.IsStory, entry.State),
                Places: TaskMapLayout.Build(entry.Zones, scale, origin, floor)))
            .ToList();
        if (groups.Count == 0) return;
        using var area = Fill(UiTokens.Back);
        using var line = Stroke(Color.White, 1);
        foreach (var group in groups)
        {
            var dim = !group.First.IsStory && group.State is TaskState.Finished or TaskState.Failed;
            foreach (var z in group.Zones)
            {
                if (z.Points.Length < 3) continue;
                var otherFloor = z.FloorKnown && z.Floor != floor;
                using var path = Polygon(z.Points.Select(p => new SKPoint(origin.X + p.X * scale, origin.Y + p.Y * scale)));
                area.Color = Ink(group.Color, otherFloor ? .06f : dim ? .10f : .22f);
                line.Color = Ink(Color.White, otherFloor ? .26f : dim ? .50f : 1);
                line.StrokeWidth = otherFloor ? 1.1f : 1.8f;
                g.DrawPath(path, area);
                g.DrawPath(path, line);
                line.StrokeWidth = 1;
                line.Color = Ink(group.Color, otherFloor ? .24f : dim ? .55f : 1);
                g.DrawPath(path, line);
            }

            if (!string.Equals(group.First.TaskId, SelectedTaskId, StringComparison.OrdinalIgnoreCase)) continue;
            var links = TaskMapLayout.LinkPoints(group.Places, floor);
            if (links.Length < 2) continue;
            using var link = Stroke(group.Color, 2.1f, .8f);
            using var dashes = SKPathEffect.CreateDash([12, 8], 0);
            link.PathEffect = dashes;
            using var route = Polygon(links.Select(p => new SKPoint(p.X, p.Y)), close: false);
            g.DrawPath(route, link);
        }

        using var numbers = Text(9, true);
        using var name = Text(12, true);
        using var halo = Fill(UiTokens.Back, .8f);
        var occupied = ReservedAreas();
        var view = new RectangleF(0, 0, WidthDip, HeightDip);
        foreach (var group in groups)
        {
            for (var i = 0; i < group.Places.Count; i++)
            {
                var place = group.Places[i];
                var (x, y) = (place.Point.X, place.Point.Y);
                if (!view.Contains(x, y)) continue;
                var alpha = place.Floor == floor ? 1 : .66f;
                area.Color = Ink(group.Color, alpha);
                line.Color = Ink(Color.White, alpha);
                line.StrokeWidth = 1.8f;
                g.DrawCircle(x, y, 7.5f, area);
                g.DrawCircle(x, y, 7.5f, line);
                if (place.Floor != floor)
                {
                    var sign = place.Floor > floor ? -1 : 1;
                    using var arrow = Polygon([new(x, y + sign * 4.6f), new(x - 3.8f, y - sign * 2.8f), new(x + 3.8f, y - sign * 2.8f)]);
                    area.Color = SKColors.White;
                    g.DrawPath(arrow, area);
                }
                if (group.Places.Count > 1)
                {
                    area.Color = Ink(UiTokens.ButtonBack);
                    line.Color = Ink(group.Color);
                    line.StrokeWidth = 1.2f;
                    var bx = x + 7;
                    var by = y - 9;
                    var r = i >= 9 ? 8 : 7;
                    g.DrawCircle(bx, by, r, area);
                    g.DrawCircle(bx, by, r, line);
                    CenterText(g, (i + 1).ToString(), bx, by, numbers);
                }
                var hit = group.Places.Count > 1 ? new RectangleF(x - 9, y - 16, 24, 25) : new RectangleF(x - 9, y - 9, 18, 18);
                occupied.Add(hit);
                _taskHits.Add((group.First, hit));
            }
        }

        foreach (var group in groups)
        {
            var visible = false;
            for (var i = 0; i < group.Places.Count; i++)
            {
                var place = group.Places[i];
                var (x, y) = (place.Point.X, place.Point.Y);
                if (!view.Contains(x, y)) continue;
                visible = true;
                var text = TaskMapLayout.Label(group.First.TaskName, i, group.Places.Count, place.Candidate);
                var width = name.MeasureText(text) + 8;
                foreach (var (dx, dy) in new[] { (16f, -21f), (16f, 6f), (-width - 10, -23f), (-width - 10, 6f) })
                {
                    var box = new RectangleF(Math.Clamp(x + dx, 3, Math.Max(3, WidthDip - width - 3)),
                        Math.Clamp(y + dy, 3, Math.Max(3, HeightDip - 24)), width, 20);
                    if (occupied.Any(other => other.IntersectsWith(box))) continue;
                    occupied.Add(box);
                    _taskHits.Add((group.First, box));
                    var opacity = place.Floor == floor ? 1 : .72f;
                    name.Color = Ink(group.First.IsStory ? UiTokens.StoryMarker : Color.White, opacity);
                    halo.Color = Ink(UiTokens.Back, opacity * .82f);
                    g.DrawRoundRect(SKRect.Create(box.X, box.Y, width, 20), 4, 4, halo);
                    CenterText(g, text, box.X + width / 2, box.Y + 10, name);
                    break;
                }
            }
            if (!visible && group.Places.Count > 0 && WidthDip >= 80 && HeightDip >= 80)
                DrawDirection(g, group.First, group.Places[0].Point, group.Color, occupied);
        }
    }

    private void DrawDirection(SKCanvas g, ZoneShape zone, PointF p, Color color, List<RectangleF> occupied)
    {
        var dx = p.X - WidthDip / 2;
        var dy = p.Y - HeightDip / 2;
        var scale = Math.Min((WidthDip / 2 - 23) / Math.Max(.01f, Math.Abs(dx)),
                             (HeightDip / 2 - 23) / Math.Max(.01f, Math.Abs(dy)));
        var x = WidthDip / 2 + dx * scale;
        var y = HeightDip / 2 + dy * scale;
        if (x > WidthDip - 72 && y > HeightDip - 200) x = WidthDip - 76;
        if (x > WidthDip - 72 && FloorAt(new(WidthDip - 40, y)) != null) x = WidthDip - 76;
        var marker = new RectangleF(x - 11, y - 11, 22, 22);
        if (occupied.Any(r => r.IntersectsWith(marker))) return;
        occupied.Add(marker);
        _taskHits.Add((zone, marker));
        using var background = Fill(UiTokens.Back, .88f);
        using var outline = Stroke(color, 1.7f);
        using var arrow = Fill(color);
        using var triangle = Polygon([new(6, 0), new(-4, -5), new(-4, 5)]);
        g.DrawCircle(x, y, 10, background);
        g.DrawCircle(x, y, 10, outline);
        g.Save();
        g.Translate(x, y);
        g.RotateRadians(MathF.Atan2(dy, dx));
        g.DrawPath(triangle, arrow);
        g.Restore();
        using var name = Text(11);
        var title = zone.TaskName;
        var width = name.MeasureText(title) + 8;
        var plate = new RectangleF(Math.Clamp(x + (dx < 0 ? 14 : -width - 14), 3, Math.Max(3, WidthDip - width - 3)), y - 9, width, 18);
        if (occupied.Any(r => r.IntersectsWith(plate))) return;
        occupied.Add(plate);
        _taskHits.Add((zone, plate));
        g.DrawRoundRect(SKRect.Create(plate.X, plate.Y, width, 18), 4, 4, background);
        CenterText(g, title, plate.X + width / 2, y, name);
    }
}
