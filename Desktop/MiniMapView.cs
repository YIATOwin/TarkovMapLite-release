using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using static TarkovMapLite.MapRenderArt;

namespace TarkovMapLite;

internal sealed class MiniMapView(MapRenderCache tiles) : Control
{
    private static readonly Color Mint = Color.FromArgb(124, 246, 186);
    private static readonly Color Night = Color.FromArgb(11, 20, 25);
    private MiniMapOptions _options = new();
    internal MiniMapFrame? Frame { get; private set; }
    internal MapMarker? Target { get; private set; }

    public void Update(MiniMapFrame frame, MiniMapOptions options)
    {
        if (frame == Frame && options == _options) return;
        Frame = frame;
        _options = options;
        Target = frame.Destination(options.Audience);
        InvalidateVisual();
    }

    public override void Render(Avalonia.Media.DrawingContext context)
    {
        if (Frame is not { } frame || Bounds.Width < 40 || Bounds.Height < 40) return;
        var w = (float)Bounds.Width;
        var h = (float)Bounds.Height;
        var dpi = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        // Draw into the small crop directly. Avalonia can then composite the whole bitmap
        // with View.Opacity, which a raw Skia canvas lease bypasses on software rendering.
        var size = new PixelSize((int)Math.Ceiling(w * dpi), (int)Math.Ceiling(h * dpi));
        using var bitmap = new WriteableBitmap(size, new Vector(96 * dpi, 96 * dpi), PixelFormat.Bgra8888, AlphaFormat.Premul);
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var buffer = bitmap.Lock())
        using (var surface = SKSurface.Create(info, buffer.Address, buffer.RowBytes))
            DrawCrop(surface.Canvas, frame, w, h, dpi);
        context.DrawImage(bitmap, new Rect(Bounds.Size));
    }

    private void DrawCrop(SKCanvas g, MiniMapFrame frame, float w, float h, float dpi)
    {
        g.Clear(SKColors.Transparent);
        g.Scale(dpi);
        using var shape = new SKPath();
        var area = SKRect.Create(w, h);
        if (_options.Round) shape.AddOval(area);
        else shape.AddRoundRect(area, 12, 12);
        g.ClipPath(shape, SKClipOperation.Intersect, true);
        g.DrawColor(Ink(Night));
        if (frame.HasPosition) DrawPosition(g, frame, w, h);
        else DrawWaiting(g, frame, w, h);
        using var edge = Stroke(Color.FromArgb(153, 183, 194), 2.5f, .65f);
        g.DrawPath(shape, edge);
    }

    private static void DrawWaiting(SKCanvas g, MiniMapFrame frame, float w, float h)
    {
        var x = w / 2;
        var y = h / 2;
        using var rings = Stroke(Color.FromArgb(113, 176, 180), 1, .13f);
        for (float r = 36; r < w; r += 32) g.DrawCircle(x, y, r, rings);
        using var icon = new Symbols();
        icon.Draw(g, LayerIcon.Extract, new PointF(x, y - 31), 30, Mint, 1);
        using var label = Text(15, true);
        CenterText(g, frame.Fix == null ? "等待游戏截图" : "坐标超出地图", x, y + 6, label);
        using var name = Text(12);
        name.Color = Ink(Mint);
        CenterText(g, frame.Map.DisplayName + (frame.Fix == null ? "  ·  截图后定位" : "  ·  请核对地图"), x, y + 31, name);
    }

    private void DrawPosition(SKCanvas g, MiniMapFrame frame, float w, float h)
    {
        var map = frame.Map;
        var player = frame.Player!.Value;
        var scale = frame.Scale(w, _options.SpanMeters);
        var x = w / 2;
        var y = h / 2;
        var area = SKRect.Create(x - player.X * scale, y - player.Y * scale,
            (float)map.ViewBoxWidth * scale, (float)map.ViewBoxHeight * scale);
        tiles.Draw(g, map, frame.Layer, frame.Floor ?? 0, area);
        DrawingRenderer.Draw(g, frame.Markings, frame.Floor ?? 0, area, scale);

        var inset = _options.Round ? 44 : 19;
        var maxWidth = _options.Round
            ? 2 * MathF.Sqrt(y * y - MathF.Pow(y - inset + 14, 2)) - 8 : w - 24;
        var floor = map.DeckLabel(frame.Floor) ?? frame.Floor switch
        {
            null => "",
            0 => "地面",
            < 0 => "地下",
            int n => $"{n + 1}层"
        };
        var time = frame.Fix!.CapturedAt.ToString(maxWidth < 180 ? "HH:mm" : "HH:mm:ss");
        var caption = string.Join("  ", new[] { floor, frame.Mode, time }.Where(v => v.Length > 0));
        var titleY = (float)inset;
        var exitY = h - inset;
        var name = frame.Exits.Count == 0 ? "本图暂无撤离点数据" : "无匹配的撤离点";
        var distanceLabel = "";

        using var icons = new Symbols();
        if (Target is { } target)
        {
            var marker = target.Project(map);
            var dx = (marker.Screen.X - player.X) * scale;
            var dy = (marker.Screen.Y - player.Y) * scale;
            var guide = ExitGuide.Locate(dx, dy, w, h, _options.Round);
            var distance = frame.Distance(marker);
            var differentFloor = marker.FloorLayer != null && frame.Floor.HasValue ?
                MapFloors.FloorOf(map.Key, marker.FloorLayer).CompareTo(frame.Floor.Value) : 0;
            var level = differentFloor switch { 1 => "↑ ", -1 => "↓ ", _ => "" };
            var length = MathF.Sqrt(dx * dx + dy * dy);
            if (length > 32)
            {
                DrawGuide(g, guide, x, y, icons);
                // Shift a label out of the way rather than covering an exit or the player's heading.
                if (Math.Abs(guide.Point.Y - titleY) < 28)
                    titleY = guide.Point.Y + 28 <= y - 36 ? guide.Point.Y + 28 : exitY - 28;
                else if (Math.Abs(guide.Point.Y - exitY) < 28)
                    exitY = guide.Point.Y - 28 >= y + 36 ? guide.Point.Y - 28 : titleY + 28;
            }
            else
            {
                // At low zoom the destination can be under the player icon.
                using var nearby = Stroke(Mint, 3);
                if (distance <= 2) g.DrawCircle(x, y, 24, nearby);
                else
                {
                    var bearing = MathF.Atan2(dy, dx) * 180 / MathF.PI;
                    g.DrawArc(SKRect.Create(x - 24, y - 24, 48, 48), bearing - 30, 60, false, nearby);
                }
            }
            var side = MiniMapFrame.Side(marker);
            name = marker.Name + (side is "PMC" or "Scav" ? " · " + side : "");
            distanceLabel = $"{level}{distance:0} m";
        }
        Badge(g, x, titleY, maxWidth, map.DisplayName, caption, frame.Mode.Length == 0 ? Color.White : UiTokens.Warn, 11.5f);
        Badge(g, x, exitY, maxWidth, name, distanceLabel, Mint, 13);

        using var center = Fill(Night, .68f);
        using var outline = Stroke(UiTokens.PlayerGuide, 1, .85f);
        g.DrawCircle(x, y, 19, center);
        g.DrawCircle(x, y, 19, outline);
        g.Save();
        g.Translate(x, y);
        g.Scale(.73f);
        MapCanvas.DrawPlayerArrow(g, 0, 0, frame.Forward);
        g.Restore();
    }

    private static void DrawGuide(SKCanvas g, ExitGuide guide, float x, float y, Symbols icons)
    {
        var dir = guide.Direction;
        var p = guide.Point;
        var start = new SKPoint(x + 23 * dir.X, y + 23 * dir.Y);
        var end = new SKPoint(p.X - 12 * dir.X, p.Y - 12 * dir.Y);
        using var shadow = Stroke(Night, 4.5f, .85f);
        using var trail = Stroke(Mint, 2f, .95f);
        if ((end.X - start.X) * dir.X + (end.Y - start.Y) * dir.Y > 0)
        {
            using var dash = SKPathEffect.CreateDash([4, 6], 0);
            shadow.PathEffect = trail.PathEffect = dash;
            g.DrawLine(start, end, shadow);
            g.DrawLine(start, end, trail);
            shadow.PathEffect = null;
        }
        using var background = Fill(Night, .95f);
        g.DrawCircle(p, 13, background);
        if (guide.AtEdge)
        {
            SKPoint At(float d, float s) => new(p.X + d * dir.X - s * dir.Y, p.Y + d * dir.Y + s * dir.X);
            using var path = Polygon([At(10, 0), At(-7, 8), At(-3, 0), At(-7, -8)]);
            using var arrow = Fill(Mint);
            g.DrawPath(path, arrow);
        }
        else icons.Draw(g, LayerIcon.Extract, new PointF(p.X, p.Y), 22, Mint, 1);
    }

    private static void Badge(SKCanvas g, float x, float y, float maxWidth, string title,
        string value, Color color, float size)
    {
        using var label = Text(size, true);
        using var metric = Text(size, true);
        metric.Color = Ink(color);
        var right = value.Length > 0 ? metric.MeasureText(value) + 9 : 0;
        var available = Math.Max(1, maxWidth - right - 18);
        if (label.MeasureText(title) > available)
        {
            while (title.Length > 0 && label.MeasureText(title + "…") > available)
                title = title[..^1];
            title += "…";
        }
        var width = label.MeasureText(title) + right + 18;
        using var pill = Fill(Night, .94f);
        g.DrawRoundRect(SKRect.Create(x - width / 2, y - 12, width, 24), 12, 12, pill);
        CenterText(g, title, x - right / 2, y, label);
        if (right > 0) CenterText(g, value, x + (width - right - 9) / 2, y, metric);
    }
}
