using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using SkiaSharp;
using static TarkovMapLite.MapRenderArt;
using Av = Avalonia;

namespace TarkovMapLite;

internal sealed partial class MapCanvas
{
    private readonly MapRenderCache _tiles = new();
    private readonly DispatcherTimer _animation = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private bool _painted;
    private SKPicture? _oldScene, _newScene;
    private long _floorStart, _flashStart;
    private float _progress;
    private PointF? _flashWorld;
    private const float FadeDurationMs = 150;
    private const float FlashDurationMs = 1100;

    internal (int Count, long PixelBytes, bool InTransition) RenderMetrics =>
        (_tiles.Count, _tiles.PixelBytes, _oldScene != null);

    public override void Render(Av.Media.DrawingContext context)
    {
        if (WidthDip <= 0 || HeightDip <= 0) return;
        var picture = Record(g =>
        {
            if (_oldScene == null) DrawScene(g);
            else DrawTransition(g);
            if (_map == null) return;
            DrawFlash(g);
            DrawPlayer(g);
            DrawEditor(g);
            DrawAxes(g);
            DrawFloors(g);
            DrawDoorTip(g);
        });
        context.Custom(new MapRender(new Av.Rect(Bounds.Size), picture));
        _painted = _map != null;
    }

    private SKPicture Record(Action<SKCanvas> draw)
    {
        using var recorder = new SKPictureRecorder();
        var viewport = SKRect.Create(WidthDip, HeightDip);
        var canvas = recorder.BeginRecording(viewport);
        canvas.ClipRect(viewport);
        draw(canvas);
        return recorder.EndRecording();
    }

    private void DrawScene(SKCanvas canvas)
    {
        _taskHits.Clear();
        using var background = Fill(UiTokens.Back);
        canvas.DrawRect(0, 0, WidthDip, HeightDip, background);
        if (_map == null) return;
        var origin = Origin;
        var scale = (float)Scale;
        var area = SKRect.Create(origin.X, origin.Y, (float)_map.ViewBoxWidth * scale, (float)_map.ViewBoxHeight * scale);
        var ground = _tiles.Image(_map, "");
        var floor = _layer == "" ? null : _tiles.Image(_map, _layer);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low };
        if (ground != null)
        {
            // Keep roads and building footprints readable on upper floors. Underground
            // needs a fainter reference to avoid confusing surface walls with tunnels.
            paint.Color = SKColors.White.WithAlpha(floor == null ? (byte)255 : CurrentFloor < 0 ? (byte)34 : (byte)58);
            canvas.DrawImage(ground, area, paint);
        }
        if (floor != null)
        {
            paint.Color = SKColors.White;
            canvas.DrawImage(floor, area, paint);
        }

        using var symbols = new Symbols();
        var locations = ShowLabels ? DrawLabels(canvas, scale, origin) : null;
        if (ShowContainers || ShowLoot || ShowHazards || ShowSpawns || ShowStatics)
            DrawStaticMarkers(canvas, symbols, scale, origin);
        if (ShowZones)
        {
            if (SpawnPoints.Count > 0) DrawSpawnPoints(canvas, scale, origin);
            if (_projected.Count > 0) DrawTasks(canvas, scale, origin);
        }
        DrawNamedMarkers(canvas, symbols, scale, origin, locations);
    }

    private void ChangeFloor(string layer)
    {
        if (!_painted || !IsEffectivelyVisible || VisualRoot == null || WidthDip < 32 || HeightDip < 32)
        {
            StopTransition();
            _layer = layer;
            return;
        }
        try
        {
            // Repeated clicks retain the displayed blend but not a chain of reference-counted
            // full-resolution floor images. Only an interruption needs a viewport-sized bitmap.
            SKPicture from;
            if (_oldScene == null) from = Record(DrawScene);
            else
            {
                using var surface = SKSurface.Create(new SKImageInfo((int)Math.Ceiling(WidthDip), (int)Math.Ceiling(HeightDip)));
                DrawTransition(surface.Canvas);
                using var image = surface.Snapshot();
                from = Record(g => g.DrawImage(image, 0, 0));
            }
            StopTransition();
            _oldScene = from;
            _layer = layer;
            _newScene = Record(DrawScene);
            _floorStart = Stopwatch.GetTimestamp();
            _animation.Start();
        }
        catch (OutOfMemoryException)
        {
            StopTransition();
            _layer = layer;
        }
    }

    public void Flash(PointF world)
    {
        _flashWorld = world;
        _flashStart = Stopwatch.GetTimestamp();
        _animation.Start();
        InvalidateVisual();
    }

    private void AnimationTick()
    {
        if (!IsEffectivelyVisible || VisualRoot is not { } root ||
            root is Window { WindowState: WindowState.Minimized })
        {
            StopAnimation();
            InvalidateVisual();
            return;
        }
        if (_oldScene != null)
        {
            _progress = (float)Math.Min(1, Stopwatch.GetElapsedTime(_floorStart).TotalMilliseconds / FadeDurationMs);
            if (_progress >= 1) StopTransition();
        }
        if (_flashWorld != null && Stopwatch.GetElapsedTime(_flashStart).TotalMilliseconds >= FlashDurationMs)
            _flashWorld = null;
        if (_oldScene == null && _flashWorld == null) _animation.Stop();
        InvalidateVisual();
    }

    private void DrawTransition(SKCanvas canvas)
    {
        if (_oldScene == null || _newScene == null) return;
        canvas.DrawPicture(_oldScene);
        using var paint = Fill(Color.White, _progress);
        canvas.DrawPicture(_newScene, paint);
    }

    private void DrawFlash(SKCanvas canvas)
    {
        if (_flashWorld is not { } world) return;
        var center = ScreenAt(world);
        var t = (float)Math.Min(1, Stopwatch.GetElapsedTime(_flashStart).TotalMilliseconds / FlashDurationMs);
        using var pen = Stroke(UiTokens.PlayerGuide, 2.4f, 1 - t);
        using var dot = Fill(UiTokens.PlayerGuide, 1 - t);
        canvas.DrawCircle(center.X, center.Y, 10 + 34 * t, pen);
        canvas.DrawCircle(center.X, center.Y, 3, dot);
    }

    private void StopTransition()
    {
        _oldScene?.Dispose();
        _newScene?.Dispose();
        _oldScene = _newScene = null;
        _progress = 0;
        if (_flashWorld == null) _animation.Stop();
    }

    private void StopAnimation()
    {
        _flashWorld = null;
        StopTransition();
    }
}
