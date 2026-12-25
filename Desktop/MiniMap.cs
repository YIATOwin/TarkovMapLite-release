using System.Text.Json;
using SkiaSharp;

namespace TarkovMapLite;

internal sealed record MiniMapOptions
{
    public static readonly int[] Sizes = [240, 300, 360, 420, 480];
    public static readonly int[] Spans = [60, 100, 150, 200, 300, 400, 600];
    public bool Enabled { get; init; }
    public bool Round { get; init; } = true;
    public bool Locked { get; init; }
    public bool AutoFade { get; init; } = true;
    public int ActiveOpacity { get; init; } = 100;
    public int HoldSeconds { get; init; } = 3;
    public int IdleOpacity { get; init; } = 40;
    public const int MinOpacity = 5, MaxHoldSeconds = 60;
    public int Width { get; init; } = 300;
    public int SpanMeters { get; init; } = 200;
    public string Audience { get; init; } = "";
    public int? Left { get; init; }
    public int? Top { get; init; }

    public static MiniMapOptions Load()
    {
        try
        {
            var json = PlayerLocator.GetSetting("miniMap");
            if (string.IsNullOrEmpty(json)) return new();
            var o = JsonSerializer.Deserialize<MiniMapOptions>(json) ?? new();
            var active = o.ActiveOpacity is >= MinOpacity and <= 100 ? o.ActiveOpacity : 100;
            return o with
            {
                ActiveOpacity = active,
                HoldSeconds = o.HoldSeconds is >= 1 and <= MaxHoldSeconds ? o.HoldSeconds : 3,
                IdleOpacity = Math.Min(active, o.IdleOpacity is >= MinOpacity and <= 100 ? o.IdleOpacity : 40),
                Width = Sizes.Contains(o.Width) ? o.Width : 300,
                SpanMeters = Spans.Contains(o.SpanMeters) ? o.SpanMeters : 200,
                Audience = o.Audience is "pmc" or "scav" ? o.Audience : ""
            };
        }
        catch (JsonException) { return new(); }
    }

    public void Save() => PlayerLocator.SetSetting("miniMap", JsonSerializer.Serialize(this));
}

// The canvas may be browsing another map. Take the complete screenshot projection together
// and never derive distance or bearing from the main window's current pan, zoom or floor.
internal sealed record MiniMapFrame(MapProjection Map, PlayerLocator.Fix? Fix, PointF? Player,
    PointF? Forward, int? Floor, string Mode, IReadOnlyList<MapMarker> Exits, MapMarker? Pinned)
{
    public DrawingSnapshot? Markings { get; init; }
    public bool HasPosition => Fix != null && Player is { } p && p.X >= 0 && p.Y >= 0 &&
                               p.X <= Map.ViewBoxWidth && p.Y <= Map.ViewBoxHeight;

    public string Layer => Floor is null or 0 ? "" :
        Map.Layers.FirstOrDefault(l => l.Floor == Floor)?.SvgLayer ?? "";

    public static string Side(MapMarker marker) => marker.Note.ToLowerInvariant() switch
    {
        "scav" => "Scav",
        "pmc" => "PMC",
        "shared" => "通用",
        _ => ""
    };

    public static bool Matches(MapMarker m, string audience) =>
        m.Kind == "extract" && double.IsFinite(m.X) && double.IsFinite(m.Z) &&
        (audience.Length == 0 || m.Note.Equals(audience, StringComparison.OrdinalIgnoreCase) ||
         m.Note.Equals("shared", StringComparison.OrdinalIgnoreCase));

    public MapMarker? Destination(string audience)
    {
        if (!HasPosition) return null;
        if (Pinned != null && Exits.Contains(Pinned) && Matches(Pinned, "")) return Pinned;
        return Exits.Where(m => Matches(m, audience)).MinBy(m => Distance(m));
    }

    public double Distance(MapMarker m) => Math.Sqrt(Math.Pow(m.X - Fix!.X, 2) + Math.Pow(m.Z - Fix.Z, 2));

    // Horizontal field of view in world metres. Use the inverse transform to handle
    // rotated maps, non-square tile sets and per-map calibration offsets.
    public float Scale(float width, int spanMeters)
    {
        var a = MapPack.FromImage(Map, 0, 0);
        var b = MapPack.FromImage(Map, 1, 0);
        var metres = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Z - a.Z, 2));
        return (float)(width * metres / spanMeters);
    }
}

internal readonly record struct ExitGuide(SKPoint Point, SKPoint Direction, bool AtEdge)
{
    // Keep the arrow on the ray from the player, including at rectangle corners.
    public static ExitGuide Locate(float dx, float dy, float width, float height, bool round)
    {
        var x = width / 2;
        var y = height / 2;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < .001f) return new(new(x, y), default, false);
        var dir = new SKPoint(dx / length, dy / length);
        var limit = round ? Math.Min(x, y) - 15 :
            Math.Min((x - 15) / Math.Abs(dir.X), (y - 15) / Math.Abs(dir.Y));
        var radius = Math.Min(length, limit);
        return new(new(x + dir.X * radius, y + dir.Y * radius), dir, length > limit);
    }
}
