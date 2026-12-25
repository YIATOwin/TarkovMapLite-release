using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;

namespace TarkovMapLite;

// Stored coordinates are world X/Z. The phone and both Skia views use image coordinates.
internal sealed record PenLine(int Floor, int Color, float[] Points)
{
    public const int MaxValues = 4096;
    public static readonly string[] Palette = ["#FF565D", "#FFD044", "#58E698", "#48CFFF", "#BE93FF", "#FFFFFF"];

    public bool Valid() => Color >= 0 && Color < Palette.Length && Points is { Length: >= 2 and <= MaxValues }
        && Points.Length % 2 == 0 && Points.All(float.IsFinite);

    public PenLine Transform(Matrix3x2 matrix)
    {
        var values = new float[Points.Length];
        for (var i = 0; i < Points.Length; i += 2)
        {
            var p = Vector2.Transform(new(Points[i], Points[i + 1]), matrix);
            values[i] = p.X;
            values[i + 1] = p.Y;
        }
        return this with { Points = values };
    }
}

internal sealed record DrawingSnapshot(PenLine[] Lines, bool Visible, bool Undo, bool Redo)
{
    private string? _json;
    internal string MobileJson => _json ??= JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
}

internal sealed class DrawingPage
{
    // History stores references to immutable strokes. Only edits replace the array.
    public PenLine[] Lines { get; set; } = [];
    public bool Visible { get; set; } = true;
    private readonly List<PenLine[]> _undo = [];
    private readonly Stack<PenLine[]> _redo = [];
    private DrawingSnapshot? _snapshot;
    private Matrix3x2 _projection;
    [JsonIgnore] public bool Editing { get; set; }
    [JsonIgnore] public bool CanUndo => _undo.Count != 0;
    [JsonIgnore] public bool CanRedo => _redo.Count != 0;
    public event Action? Changed;

    private void Notify()
    {
        _snapshot = null;
        Changed?.Invoke();
    }

    public void Show(bool value)
    {
        if (Visible == value) return;
        Visible = value;
        if (!Visible) Editing = false;
        Notify();
    }

    // The map transform is affine, including calibration. Sample it once per view, not per vertex.
    private static Matrix3x2 Projection(MapProjection map)
    {
        var o = MapPack.ToImage(map, 0, 0);
        var a = MapPack.ToImage(map, 1, 0);
        var b = MapPack.ToImage(map, 0, 1);
        return new((float)(a.X - o.X), (float)(a.Y - o.Y), (float)(b.X - o.X), (float)(b.Y - o.Y),
            (float)o.X, (float)o.Y);
    }

    public DrawingSnapshot Snapshot(MapProjection map)
    {
        var projection = Projection(map);
        if (_snapshot != null && projection == _projection) return _snapshot;
        _projection = projection;
        return _snapshot = new(Visible ? Lines.Select(s => s.Transform(projection)).ToArray() : [],
            Visible, CanUndo, CanRedo);
    }

    private void Change(PenLine[] next)
    {
        _undo.Add(Lines);
        if (_undo.Count > 80) _undo.RemoveAt(0);
        _redo.Clear();
        Lines = next;
        Notify();
    }

    public bool Add(MapProjection map, PenLine image)
    {
        if (!image.Valid() || !Matrix3x2.Invert(Projection(map), out var inverse)) return false;
        for (var i = 0; i < image.Points.Length; i += 2)
            if (image.Points[i] < 0 || image.Points[i] > (float)map.ViewBoxWidth ||
                image.Points[i + 1] < 0 || image.Points[i + 1] > (float)map.ViewBoxHeight) return false;
        Visible = true;
        Change([.. Lines, image.Transform(inverse)]);
        return true;
    }

    public void ClearFloor(int floor)
    {
        if (Lines.Any(s => s.Floor == floor)) Change(Lines.Where(s => s.Floor != floor).ToArray());
    }

    public void Undo()
    {
        if (!CanUndo) return;
        _redo.Push(Lines);
        Lines = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Notify();
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var next)) return;
        _undo.Add(Lines);
        Lines = next;
        Notify();
    }
}

internal sealed class MapDrawings
{
    private readonly Dictionary<string, DrawingPage> _pages = new();
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly string _directory = Path.Combine(Path.GetDirectoryName(PlayerLocator.SettingsFile)!, "drawings");
    private readonly HashSet<string> _dirty = [];
    public event Action? Changed;
    public event Action<string>? Warning;

    public MapDrawings() => _save.Tick += (_, _) => Flush();

    public DrawingPage For(MapProjection map)
    {
        var key = map.Data;
        if (_pages.TryGetValue(key, out var page)) return page;
        page = new();
        var path = Path.Combine(_directory, Path.GetFileName(key) + ".json");
        try
        {
            if (File.Exists(path))
            {
                var saved = JsonSerializer.Deserialize<DrawingPage>(File.ReadAllBytes(path));
                if (saved?.Lines == null || saved.Lines.Any(s => s == null || !s.Valid())) throw new JsonException();
                page = saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Warning?.Invoke("手绘标记读取失败，本次仅在内存中绘制");
            page.Changed += () => Changed?.Invoke();
            return _pages[key] = page;
        }
        page.Changed += () =>
        {
            _dirty.Add(key);
            _save.Stop();
            _save.Start();
            Changed?.Invoke();
        };
        return _pages[key] = page;
    }

    public void Flush()
    {
        _save.Stop();
        foreach (var key in _dirty.ToArray())
        {
            var path = Path.Combine(_directory, Path.GetFileName(key) + ".json");
            try
            {
                Directory.CreateDirectory(_directory);
                File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_pages[key]));
                File.Move(path + ".tmp", path, true);
                _dirty.Remove(key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Warning?.Invoke("手绘标记未能保存，请检查存储空间和写入权限");
            }
        }
    }
}
