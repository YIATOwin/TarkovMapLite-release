using System.Text.Json;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace TarkovMapLite;

/// <summary>Only the immutable picture crosses to the compositor. It retains its own native references.</summary>
internal sealed class MapRender(Avalonia.Rect viewport, SKPicture picture) : ICustomDrawOperation
{
    public Avalonia.Rect Bounds => viewport;
    public bool HitTest(Avalonia.Point point) => Bounds.Contains(point);
    public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
    public void Dispose() => picture.Dispose();

    public void Render(Avalonia.Media.ImmediateDrawingContext context)
    {
        var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
        if (feature == null) return;
        using var lease = feature.Lease();
        lease.SkCanvas.DrawPicture(picture);
    }
}

/// <summary>Images are decoded once and evicted by actual pixel cost, including shared map variants.</summary>
internal sealed class MapRenderCache : IDisposable
{
    private const long Budget = 120L * 1024 * 1024;
    private readonly Dictionary<string, SKImage> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];
    internal long PixelBytes { get; private set; }
    internal int Count => _images.Count;

    internal void Draw(SKCanvas canvas, MapProjection map, string layer, int floorNumber, SKRect area)
    {
        var ground = Image(map, "");
        var floor = layer == "" ? null : Image(map, layer);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low };
        if (ground != null)
        {
            // Below ground the surface is only a faint reference.
            paint.Color = SKColors.White.WithAlpha(floor == null ? (byte)255 : floorNumber < 0 ? (byte)34 : (byte)58);
            canvas.DrawImage(ground, area, paint);
        }
        if (floor != null)
        {
            paint.Color = SKColors.White;
            canvas.DrawImage(floor, area, paint);
        }
    }

    internal SKImage? Image(MapProjection map, string layer)
    {
        var key = map.ImageFor(layer);
        if (_images.TryGetValue(key, out var hit))
        {
            _order.Remove(key);
            _order.Add(key);
            return hit;
        }
        using var stream = Assets.Open("maps/" + key + ".jpg") ?? Assets.Open("maps/" + key + ".png");
        if (stream == null) return null;
        using var bitmap = SKBitmap.Decode(stream);
        if (bitmap == null) return null;
        bitmap.SetImmutable();
        var image = SKImage.FromBitmap(bitmap);
        if (image == null) return null;
        _images.Add(key, image);
        _order.Add(key);
        PixelBytes += Cost(image);
        // Keep the base and one active overlay even if a single map needs more than the budget.
        while (PixelBytes > Budget && _order.Count > 2) Release(_order[0]);
        return image;
    }

    private static long Cost(SKImage image) => 4L * image.Width * image.Height;

    private void Release(string key)
    {
        _order.Remove(key);
        if (!_images.Remove(key, out var image)) return;
        PixelBytes -= Cost(image);
        image.Dispose();
    }

    public void RetainMap(MapProjection? map)
    {
        if (map == null) { Dispose(); return; }
        var keep = map.Layers.Select(l => map.ImageFor(l.SvgLayer)).Append(map.ImageFor(null))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _order.ToArray())
            if (!keep.Contains(key)) Release(key);
    }

    public void Dispose()
    {
        foreach (var image in _images.Values) image.Dispose();
        _order.Clear();
        _images.Clear();
        PixelBytes = 0;
    }
}

/// <summary>Skia paint helpers and one shared set of vector glyphs, matching the layer panel and phone.</summary>
internal static class MapRenderArt
{
    private static readonly SKTypeface Face = SKTypeface.FromFamilyName("Microsoft YaHei UI");
    private static readonly SKTypeface StrongFace = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyle.Bold);
    private static readonly Lazy<Dictionary<LayerIcon, SKPath>> Paths = new(ReadGlyphs);

    internal static SKColor Ink(Color color, float opacity = 1) =>
        new(color.R, color.G, color.B, (byte)Math.Clamp(MathF.Round(color.A * opacity), 0, 255));

    internal static SKPaint Fill(Color color, float opacity = 1) => new()
    {
        Color = Ink(color, opacity),
        IsAntialias = true
    };

    internal static SKPaint Stroke(Color color, float width, float opacity = 1) => new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = width,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        Color = Ink(color, opacity),
        IsAntialias = true
    };

    internal static SKPaint Text(float size, bool bold = false) => new()
    {
        Typeface = bold ? StrongFace : Face,
        TextSize = size,
        IsAntialias = true,
        Color = SKColors.White,
        SubpixelText = true
    };

    internal static void CenterText(SKCanvas g, string text, float x, float y, SKPaint paint)
    {
        var metrics = paint.FontMetrics;
        g.DrawText(text, x - paint.MeasureText(text) / 2, y - (metrics.Ascent + metrics.Descent) / 2, paint);
    }

    internal static SKPath Polygon(IEnumerable<SKPoint> points, bool close = true)
    {
        var path = new SKPath();
        var first = true;
        foreach (var point in points)
        {
            if (first) path.MoveTo(point);
            else path.LineTo(point);
            first = false;
        }
        if (close && !first) path.Close();
        return path;
    }

    private static Dictionary<LayerIcon, SKPath> ReadGlyphs()
    {
        using var doc = JsonDocument.Parse(Assets.ReadText("mobile/icons.json")!);
        var result = new Dictionary<LayerIcon, SKPath>();
        foreach (var icon in Enum.GetValues<LayerIcon>())
        {
            var path = new SKPath();
            foreach (var property in doc.RootElement.GetProperty(icon.ToString()).EnumerateObject())
                foreach (var shape in property.Value.EnumerateArray())
                {
                    var v = shape.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    switch (property.Name)
                    {
                        case "lines":
                            path.MoveTo(v[0], v[1]);
                            for (var i = 2; i < v.Length; i += 2) path.LineTo(v[i], v[i + 1]);
                            if (v[0] == v[^2] && v[1] == v[^1]) path.Close();
                            break;
                        case "rects": path.AddRect(SKRect.Create(v[0], v[1], v[2], v[3])); break;
                        case "circles": path.AddCircle(v[0], v[1], v[2]); break;
                        case "ellipses": path.AddOval(SKRect.Create(v[0], v[1], v[2], v[3])); break;
                    }
                }
            result[icon] = path;
        }
        return result;
    }

    /// <summary>Use fixed-size sprites in the dense layers. Reuse one sprite across sizes, zoom and opacity.</summary>
    internal sealed class Symbols : IDisposable
    {
        private static readonly Dictionary<(LayerIcon Icon, int Color), SKImage> Sprites = [];
        private readonly SKPaint _paint = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
        private static SKImage MakeImage(LayerIcon icon, Color color)
        {
            using var surface = SKSurface.Create(new SKImageInfo(48, 48));
            var g = surface.Canvas;
            g.Clear(SKColors.Transparent);
            g.Translate(4, 4);
            g.Scale(40f / 24);
            using var outline = Stroke(UiTokens.IconOutline, 5);
            using var ink = Stroke(color, 2.35f);
            g.DrawPath(Paths.Value[icon], outline);
            g.DrawPath(Paths.Value[icon], ink);
            return surface.Snapshot();
        }

        internal void Draw(SKCanvas g, LayerIcon icon, PointF center, float size, Color color, float opacity)
        {
            var key = (icon, color.ToArgb());
            if (!Sprites.TryGetValue(key, out var sprite))
                Sprites[key] = sprite = MakeImage(icon, color);
            _paint.Color = Ink(Color.White, opacity);
            g.DrawImage(sprite, SKRect.Create(center.X - size / 2, center.Y - size / 2, size, size), _paint);
        }
        public void Dispose() => _paint.Dispose();
    }
}
