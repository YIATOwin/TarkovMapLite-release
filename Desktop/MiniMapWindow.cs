using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Brushes = Avalonia.Media.Brushes;
using Avalonia.Platform;

namespace TarkovMapLite;

// Shown without an owner so that minimizing the main map leaves the overlay visible.
internal sealed class MiniMapWindow : Window
{
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    internal MiniMapView View { get; }
    private bool _round, _locked;
    private int _addedStyles;
    private (int Width, int Height, bool Round) _region;

    public MiniMapWindow(MapRenderCache tiles)
    {
        Title = "TarkovMapLite · 悬浮小地图";
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = View = new MiniMapView(tiles);
        Opened += (_, _) => { UpdateShape(); UpdateInput(); };
        SizeChanged += (_, _) => UpdateShape();
        ScalingChanged += (_, _) => { UpdateShape(); View.InvalidateVisual(); };
        PointerPressed += (_, e) =>
        {
            if (!_locked && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                BeginMoveDrag(e);
            }
        };
    }

    public void Configure(MiniMapOptions options)
    {
        _round = options.Round;
        Width = options.Width;
        Height = _round ? Width : Math.Round(Width * .75);
        _locked = options.Locked;
        Cursor = _locked ? Cursor.Default : MoveCursor;
        UpdateShape();
        UpdateInput();
    }

    internal static PixelPoint Place(PixelRect desktop, double scaling, double width, double height, PixelPoint? saved)
    {
        var margin = (int)Math.Round(20 * scaling);
        var right = Math.Max(desktop.X, desktop.Right - (int)Math.Ceiling(width * scaling));
        var bottom = Math.Max(desktop.Y, desktop.Bottom - (int)Math.Ceiling(height * scaling));
        return new PixelPoint(Math.Clamp(saved?.X ?? desktop.X + margin, desktop.X, right),
            Math.Clamp(saved?.Y ?? desktop.Y + margin, desktop.Y, bottom));
    }

    // A native region also cuts off the invisible corners for hit testing on software-rendered windows.
    private void UpdateShape()
    {
        if (!IsVisible || this.TryGetPlatformHandle()?.Handle is not { } handle || handle == 0) return;
        var size = PixelSize.FromSize(ClientSize, RenderScaling);
        if (size.Width < 2 || size.Height < 2 || _region == (size.Width, size.Height, _round)) return;
        var radius = (int)Math.Round(24 * RenderScaling);
        var region = _round ? CreateEllipticRgn(0, 0, size.Width + 1, size.Height + 1)
            : CreateRoundRectRgn(0, 0, size.Width + 1, size.Height + 1, radius, radius);
        if (region == 0) return;
        // Windows takes ownership only on success.
        if (SetWindowRgn(handle, region, true) == 0) DeleteObject(region);
        else _region = (size.Width, size.Height, _round);
    }

    private const int ExtendedStyle = -20;
    private const int Transparent = 0x20, Layered = 0x80000, NoActivate = 0x08000000;

    private void UpdateInput()
    {
        if (!IsVisible || this.TryGetPlatformHandle()?.Handle is not { } handle || handle == 0) return;
        var current = GetWindowLongW(handle, ExtendedStyle);
        if (_locked)
        {
            const int mask = Transparent | Layered | NoActivate;
            _addedStyles |= mask & ~current;
            SetWindowLongW(handle, ExtendedStyle, current | mask);
            if ((current & Layered) == 0) SetLayeredWindowAttributes(handle, 0, 255, 2);
        }
        else if (_addedStyles != 0)
        {
            SetWindowLongW(handle, ExtendedStyle, current & ~_addedStyles);
            _addedStyles = 0;
        }
    }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateEllipticRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int rx, int ry);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
}
