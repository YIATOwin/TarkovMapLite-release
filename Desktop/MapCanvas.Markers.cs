using SkiaSharp;
using static TarkovMapLite.MapRenderArt;

namespace TarkovMapLite;

internal sealed partial class MapCanvas
{
    private List<RectangleF> DrawLabels(SKCanvas g, float scale, PointF origin)
    {
        using var label = Text(12, true);
        label.Color = new(236, 228, 198);
        using var halo = Stroke(UiTokens.Back, 3, .86f);
        halo.Typeface = label.Typeface;
        halo.TextSize = label.TextSize;
        var placed = new List<RectangleF>();
        foreach (var (p, name) in MapLabels.For(_map).OrderByDescending(e => e.Label.Size))
        {
            if (placed.Count >= 90) break;
            var x = origin.X + p.X * scale;
            var y = origin.Y + p.Y * scale;
            if (x < -80 || x > WidthDip + 80 || y < -20 || y > HeightDip + 20) continue;
            var width = label.MeasureText(name.Text) + 8;
            var box = new RectangleF(x - width / 2, y - 10, width, 20);
            if (placed.Any(r => r.IntersectsWith(box))) continue;
            placed.Add(box);
            CenterText(g, name.Text, x, y, halo);
            CenterText(g, name.Text, x, y, label);
        }
        return placed;
    }

    private void DrawStaticMarkers(SKCanvas g, Symbols icons, float scale, PointF origin)
    {
        var layer = MapMarkers.For(_map);
        if (layer.IsEmpty || _map == null) return;
        var key = _map.Key;
        PointF At(PointF p) => new(origin.X + p.X * scale, origin.Y + p.Y * scale);
        var view = new RectangleF(-20, -20, WidthDip + 40, HeightDip + 40);
        if (ShowHazards)
        {
            using var fill = Fill(UiTokens.Danger, .20f);
            using var edge = Stroke(UiTokens.Danger, 1.2f, .8f);
            foreach (var (ring, _) in layer.HazardAreas)
            {
                using var path = Polygon(ring.Select(At).Select(p => new SKPoint(p.X, p.Y)));
                g.DrawPath(path, fill);
                g.DrawPath(path, edge);
            }
        }

        if (ShowContainers)
        {
            var size = Math.Clamp(10f + 3 * MathF.Log2((float)_zoom), 10, 18);
            foreach (var (point, kind, y, floor) in layer.Containers)
            {
                var p = At(point);
                if (!view.Contains(p) || HiddenContainerKinds.Contains(kind)) continue;
                icons.Draw(g, MarkerIcons.Container(kind), p, size, ContainerKinds.Resolve(kind).Color,
                    MarkerFloors.Opacity(key, y, _layer, floor));
            }
        }
        if (ShowLoot)
        {
            var size = Math.Clamp(9f + 3 * MathF.Log2((float)_zoom), 9, 16);
            foreach (var loot in layer.Loose)
            {
                var p = At(loot.Point);
                if (!view.Contains(p) || !LootKinds.Visible(loot.Mask, HiddenLootKinds)) continue;
                var category = LootKinds.Dominant(loot.Mask);
                icons.Draw(g, MarkerIcons.Loot(category.Bit), p, size, category.Color,
                    MarkerFloors.Opacity(key, loot.Y, _layer, loot.FloorLayer));
            }
        }

        void Static(PointF position, string? floor, LayerIcon icon, float size, Color color)
        {
            var p = At(position);
            if (view.Contains(p)) icons.Draw(g, icon, p, size, color, MarkerFloors.OpacityForLayer(floor, _layer));
        }
        if (ShowHazards)
            foreach (var (point, _, floor) in layer.Hazards)
                Static(point, floor, LayerIcon.Hazard, 15, UiTokens.Danger);
        if (ShowSpawns)
            foreach (var (point, cats, _, floor) in layer.Spawns)
            {
                var icon = cats.Contains('o') ? LayerIcon.Boss : cats.Contains('s') ? LayerIcon.Sniper : LayerIcon.Spawn;
                var color = cats.Contains('o') ? UiTokens.Info : cats.Contains('p') ? UiTokens.PlayerSpawn
                    : cats.Contains('s') ? UiTokens.Danger : UiTokens.Warn;
                Static(point, floor, icon, cats.Contains('o') ? 16 : 14, color);
            }
        if (ShowStatics)
            foreach (var (point, floor) in layer.Statics)
                Static(point, floor, LayerIcon.Weapon, 15, UiTokens.TextMain);
    }

    private void DrawSpawnPoints(SKCanvas g, float scale, PointF origin)
    {
        using var fill = Fill(UiTokens.Warn);
        using var ring = Stroke(UiTokens.Back, 1.25f);
        foreach (var point in SpawnPoints)
        {
            var x = origin.X + point.X * scale;
            var y = origin.Y + point.Y * scale;
            if (x < -8 || x > WidthDip + 8 || y < -8 || y > HeightDip + 8) continue;
            var opacity = MarkerFloors.OpacityForLayer(SpawnPointLayers.GetValueOrDefault(point), _layer);
            fill.Color = Ink(Color.FromArgb(255, 196, 64), opacity);
            ring.Color = Ink(UiTokens.Back, opacity);
            g.DrawCircle(x, y, 4, fill);
            g.DrawCircle(x, y, 4, ring);
        }
    }

    private void DrawNamedMarkers(SKCanvas g, Symbols icons, float scale, PointF origin, List<RectangleF>? locations)
    {
        if (!ShowExtracts && !ShowBtr && !ShowSwitches && !ShowDoors) return;
        using var label = Text(11.5f);
        using var halo = Fill(UiTokens.Back);
        var occupied = ReservedAreas();
        occupied.AddRange(_taskHits.Select(t => t.Box));
        var reserved = occupied.Count;
        if (locations != null) occupied.AddRange(locations);
        var names = new List<(PointF P, float Alpha, LayerIcon Icon, Color Color, string Name)>();
        var view = new RectangleF(-24, -24, WidthDip + 48, HeightDip + 48);
        PointF At(PointF p) => new(origin.X + p.X * scale, origin.Y + p.Y * scale);
        void Draw(PointF pixel, string? floor, LayerIcon icon, Color color, string name, bool power = false)
        {
            var p = At(pixel);
            if (!view.Contains(p)) return;
            var opacity = MarkerFloors.OpacityForLayer(floor, _layer);
            icons.Draw(g, icon, p, 18, color, opacity);
            if (power)
            {
                halo.Color = Ink(UiTokens.SwitchMarker, opacity);
                g.DrawCircle(p.X + 5, p.Y - 6, 2, halo);
            }
            occupied.Add(new RectangleF(p.X - 9, p.Y - 9, 18, 18));
            if (!string.IsNullOrWhiteSpace(name)) names.Add((p, opacity, icon, color, name));
        }

        if (ShowExtracts)
        {
            foreach (var m in Extracts.OrderBy(e => MarkerFloors.OpacityForLayer(e.FloorLayer, _layer)))
                Draw(m.Screen, m.FloorLayer, LayerIcon.Extract, Color.FromArgb(120, 220, 150), m.Name);
            foreach (var m in Transits.OrderBy(e => MarkerFloors.OpacityForLayer(e.FloorLayer, _layer)))
                Draw(m.Screen, m.FloorLayer, LayerIcon.Transit, UiTokens.Info, m.Name);
        }
        if (ShowBtr)
            foreach (var m in BtrStops)
                Draw(m.Screen, m.FloorLayer, LayerIcon.Btr, UiTokens.Transport, m.Name);
        if (ShowSwitches)
            foreach (var m in Switches)
                Draw(m.Screen, m.FloorLayer, LayerIcon.Switch, UiTokens.SwitchMarker, m.Label);
        if (ShowDoors)
        {
            var showNames = _zoom >= 1.25 || Doors.Count(m => view.Contains(At(m.Screen))) <= 12;
            foreach (var m in Doors)
                Draw(m.Screen, m.FloorLayer, LayerIcon.Door, UiTokens.Warn, showNames ? m.Name : "", m.NeedsPower);
        }

        // Reserve all icon positions first, so a later icon cannot cover an earlier label.
        foreach (var (p, opacity, icon, color, name) in names.OrderBy(m => m.Icon == LayerIcon.Door)
                     .ThenByDescending(m => m.Alpha))
        {
            var width = label.MeasureText(name) + 8;
            var plate = PlaceName(p, width, icon == LayerIcon.Door, occupied, reserved);
            if (plate.IsEmpty) continue;
            occupied.Add(plate);
            if (Math.Abs(plate.Top + 9 - p.Y) > 10)
            {
                using var link = Stroke(color, 1, .72f * opacity);
                g.DrawLine(p.X, p.Y, Math.Clamp(p.X, plate.Left, plate.Right), plate.Top + 9, link);
            }
            halo.Color = Ink(UiTokens.Back, .84f * opacity);
            label.Color = Ink(Color.White, opacity);
            g.DrawRoundRect(SKRect.Create(plate.X, plate.Y, plate.Width, plate.Height), 4, 4, halo);
            CenterText(g, name, plate.X + width / 2, plate.Y + 9, label);
        }
    }

    private RectangleF PlaceName(PointF p, float width, bool door, List<RectangleF> occupied, int reserved)
    {
        // Extracts, switches and transit names stay visible even at overview zoom. Door
        // labels can yield space in dense buildings since their keys are always hoverable.
        ReadOnlySpan<int> offsets = [0, -19, 19, -38, 38, -57, 57];
        var best = RectangleF.Empty;
        var min = float.MaxValue;
        foreach (var shift in offsets)
        {
            if (door && shift != 0) break;
            for (int side = 0; side < 2; side++)
            {
                var x = side == 0 ? p.X + 10 : p.X - width - 10;
                var rect = new RectangleF(Math.Clamp(x, 2, Math.Max(2, WidthDip - width - 2)),
                    Math.Clamp(p.Y - 9 + shift, 2, Math.Max(2, HeightDip - 20)), width, 18);
                float overlap = 0;
                for (var i = 0; i < occupied.Count && overlap < min; i++)
                {
                    var other = occupied[i];
                    if (!other.IntersectsWith(rect)) continue;
                    var intersection = RectangleF.Intersect(other, rect);
                    overlap += intersection.Width * intersection.Height + (i < reserved ? 5000 : 0);
                }
                if (overlap == 0) return rect;
                if (!door && overlap < min) { best = rect; min = overlap; }
            }
        }
        return best;
    }
}
