using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using TarkovMapLite;

internal static partial class DesktopChecks
{
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);

    private static async Task CaptureMini(Control control, string output, string name)
    {
        await Task.Delay(170);
        control.UpdateLayout();
        using var bmp = new RenderTargetBitmap(PixelSize.FromSize(control.Bounds.Size, 1));
        bmp.Render(control);
        bmp.Save(Path.Combine(output, name + ".png"));
    }

    private static void NativeShape(MiniMapWindow window, bool round, bool locked)
    {
        var handle = window.TryGetPlatformHandle()!.Handle;
        var style = GetWindowLongW(handle, -20);
        Check((style & 8) != 0, "Native overlay lost topmost");
        Check(((style & 0x20) != 0) == locked, "Native mouse passthrough mismatch");
        var region = CreateRectRgn(0, 0, 1, 1);
        try
        {
            var w = (int)(window.ClientSize.Width * window.RenderScaling);
            var h = (int)(window.ClientSize.Height * window.RenderScaling);
            Check(GetWindowRgn(handle, region) > 0 && PtInRegion(region, w / 2, h / 2) &&
                  PtInRegion(region, w / 10, h / 10) != round, "Native window shape differs from map");
        }
        finally { DeleteObject(region); }
    }

    private static async Task OpenMiniMap(MainWindow app, string output)
    {
        Check(!MiniMapOptions.Load().Enabled && Get<MiniMapWindow?>(app, "_miniWindow") == null, "Overlay not opt-in");
        PlayerLocator.SetSetting("miniMap", """{"Width":800000,"SpanMeters":0,"Audience":"invalid"}""");
        Check(MiniMapOptions.Load() == new MiniMapOptions(), "Unsafe mini map preferences");
        PlayerLocator.SetSetting("miniMap", """{"Locked":true,"Width":360}""");
        Check(MiniMapOptions.Load() is { Locked: true, Width: 360, AutoFade: true, ActiveOpacity: 100, HoldSeconds: 3, IdleOpacity: 40 },
            "Pre-fade preferences did not migrate");
        PlayerLocator.SetSetting("miniMap", """{"HoldSeconds":-1,"ActiveOpacity":120,"IdleOpacity":0}""");
        Check(MiniMapOptions.Load() == new MiniMapOptions(), "Invalid fade preferences");
        PlayerLocator.SetSetting("miniMap", """{"HoldSeconds":10,"ActiveOpacity":65,"IdleOpacity":85}""");
        Check(MiniMapOptions.Load() is { ActiveOpacity: 65, HoldSeconds: 10, IdleOpacity: 65 }, "Inverted opacity range");
        Call(app, "OpenSection", Section.MiniMap);
        await Task.Delay(170);
        var panel = Get<Control>(app, "_temporary");
        var enabled = panel.GetVisualDescendants().OfType<CheckBox>().First();
        enabled.IsChecked = true;
        var window = Get<MiniMapWindow>(app, "_miniWindow");
        await CaptureMini(window.View, output, "mini-wait");
        Check(window.IsVisible && window.Topmost && !window.ShowInTaskbar &&
              window.SystemDecorations == SystemDecorations.None && !window.ShowActivated && window.Owner == null,
              "Overlay is not a separate topmost tool window");
        NativeShape(window, true, false);
        app.WindowState = WindowState.Minimized;
        await Task.Delay(110);
        Check(window.IsVisible && window.WindowState == WindowState.Normal, "Minimizing the main window hid the overlay");
        app.WindowState = WindowState.Normal;
        await Task.Delay(100);
        Check(window.View.Frame is { HasPosition: false } && window.View.Target == null, "Stale player on overlay");
        var options = MiniMapOptions.Load();
        Check(options.Enabled && options.Round && !options.Locked &&
              options is { AutoFade: true, ActiveOpacity: 100, HoldSeconds: 3, IdleOpacity: 40 }, "Overlay defaults");
        Check(MiniMapWindow.Place(new(-1920, 0, 1920, 1080), 1.5, 300, 240, new(-10, 1050)) == new PixelPoint(-450, 720),
            "DPI positioning on a secondary monitor");
        Check(MiniMapWindow.Place(new(0, 0, 1920, 1080), 1, 300, 300, null) == new PixelPoint(20, 20), "Position reset");
    }

    private static async Task CheckMiniMap(MainWindow app, string output)
    {
        var canvas = Get<MapCanvas>(app, "_canvas");
        var window = Get<MiniMapWindow>(app, "_miniWindow");
        var view = window.View;
        var frame = view.Frame!;
        Check(frame.HasPosition && frame.Player == canvas.PlayerPosition && frame.Forward == canvas.PlayerForward &&
              frame.Floor == canvas.PlayerFloor && frame.Mode == "临时", "Live screenshot did not reach mini map");
        Check(view.Target != null && frame.Exits.MinBy(x => frame.Distance(x)) == view.Target, "Nearest exit");
        Check(Math.Abs(frame.Scale(300, 100) / frame.Scale(300, 200) - 2) < .001, "Wrong scale ratio");
        foreach (var map in MapPack.Maps)
        {
            var sample = frame with { Map = map };
            var scale = sample.Scale(360, 200);
            var a = MapPack.FromImage(map, 10, 20);
            var b = MapPack.FromImage(map, 10 + 360 / scale, 20);
            var distance = Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Z - b.Z, 2));
            Check(Math.Abs(distance - 200) < .01, "Mini map width in metres: " + map.Key);
        }
        Check((frame with { Exits = [], Pinned = null }).Destination("") == null, "Invented exit");
        Check(!(frame with { Player = new(-1, -1) }).HasPosition, "Accepted out-of-bounds preview");
        foreach (var audience in new[]{"pmc","scav"})
        {
            var expected = frame.Exits.Where(x => x.Note == "shared" || x.Note == audience).MinBy(x => frame.Distance(x));
            Check(frame.Destination(audience) == expected, "Faction/neutral filtering");
        }
        var circle = ExitGuide.Locate(500, 500, 300, 300, true);
        Check(circle.AtEdge && Math.Abs(Math.Sqrt(2) * (circle.Point.X - 150) - 135) < .01, "Circle indicator clipped");
        var rect = ExitGuide.Locate(-600, 150, 320, 240, false);
        Check(rect.AtEdge && Math.Abs(rect.Point.X - 15) < .01 && Math.Abs(rect.Point.Y - 156.25) < .01, "Rectangle ray");
        Check(ExitGuide.Locate(0, 0, 300, 300, true) is { AtEdge: false, Point.X: 150, Point.Y: 150 }, "Zero distance");
        Check(ExitGuide.Locate(0, -500, 320, 240, false) is { AtEdge: true, Point.Y: 15 }, "Vertical ray");
        await CaptureMini(view, output, "mini-round");
        var panel = Get<Control>(app, "_temporary");
        var controls = panel.GetVisualDescendants().ToArray();
        var inputs = controls.OfType<ComboBox>().ToArray();
        var lockMouse = controls.OfType<CheckBox>().Single(c => c.Content as string == "锁定位置并穿透鼠标");
        inputs[2].SelectedIndex = 1;
        Check(view.Target == frame.Destination("pmc"), "Audience selector");
        var index = Enumerable.Range(3, inputs[2].ItemCount - 3).First(i => inputs[2].Items[i]!.ToString()!.Contains("D-2"));
        inputs[2].SelectedIndex = index;
        Check(view.Target?.Name == "D-2" && view.Frame?.Pinned == view.Target, "Pinned extract");
        inputs[0].SelectedIndex = 0;
        inputs[1].SelectedIndex = 5;
        await CaptureMini(view, output, "mini-in-range");
        var position = canvas.PlayerPosition!.Value;
        var exit = view.Target!.Project(frame.Map);
        var zoom = frame.Scale(240, 400);
        var inside = ExitGuide.Locate((exit.Screen.X-position.X)*zoom,(exit.Screen.Y-position.Y)*zoom,240,240,true);
        Check(!inside.AtEdge && view.Bounds.Width == 240, "Nearby exit wasn't inside the visible range");
        inputs[0].SelectedIndex = 2;
        inputs[1].SelectedIndex = 1;
        controls.OfType<Button>().Single(b => b.Content as string == "矩形").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        lockMouse.IsChecked = true;
        await CaptureMini(view, output, "mini-rectangle");
        await CaptureMini(app, output, "mini-settings");
        NativeShape(window, false, true);
        Check(Math.Abs(view.Bounds.Width - 360) < 1 && Math.Abs(view.Bounds.Height - 270) < 1 &&
              MiniMapOptions.Load() is { Width: 360, SpanMeters: 100, Round: false, Locked: true, Audience: "pmc" },
            "Size or zoom preference lost");
        await CheckMiniMapFade(app, window, controls, output);
        lockMouse.IsChecked = false;
        NativeShape(window, false, false);
        var original = view.Frame!;
        canvas.ZoomBy(1.5);
        canvas.ShowFloor(1);
        Call(app, "SelectMap", "customs", false);
        Check(view.Frame == original && view.Target == original.Pinned, "Browser map or zoom replaced the live minimap");
        Call(app, "SelectMap", "reserve-tiles", false);
        Check(view.Frame!.Map.Key == "reserve-tiles" && view.Target == original.Pinned && view.Frame.Player == canvas.PlayerPosition,
            "Map variant not reprojected");
        Call(app, "SelectMap", "reserve", false);
        var settings = MiniMapOptions.Load();
        var testView = new MiniMapView(canvas.Tiles) { Width = 360, Height = 360 };
        var testFix = frame.Fix! with { X = -45, Z = 15, Y = -6 };
        var center = MapPack.ToImage(frame.Map, testFix.X, testFix.Z);
        testView.Update(frame with { Fix = testFix, Player = new((float)center.X, (float)center.Y),
            Floor = 0, Mode = "测试", Pinned = view.Target }, settings with { Round = true, SpanMeters = 300 });
        testView.Measure(new Avalonia.Size(360, 360));
        testView.Arrange(new Rect(0, 0, 360, 360));
        await CaptureMini(testView, output, "mini-ground");
        Call(app, "BeginRaid", "reserve", DateTime.Now);
        Call(app, "UpdateLocationStatus");
        Check(view.Frame!.Fix == null && view.Target == null, "Same-map raid retained last location");
        Console.WriteLine("PASS mini map shapes, live projection, guidance, settings, desktop isolation and native input styles");
    }

    private static async Task CheckMiniMapFade(MainWindow app, MiniMapWindow window, Visual[] controls, string output)
    {
        var toggle = controls.OfType<CheckBox>().Single(c => c.Content as string == "定位后自动淡化");
        var numbers = controls.OfType<NumericUpDown>().ToArray();
        var view = window.View;
        bool Opacity(double expected) => Math.Abs(view.Opacity - expected) < .001;
        Check(toggle.IsChecked == true && numbers.Select(n => n.Value).SequenceEqual(new decimal?[] { 100, 3, 40 }),
            "Unexpected default fade controls");
        for (int i = 0; i < 42 && !Opacity(.4); i++)
        {
            await Task.Delay(100);
            Call(app, "PollLocation");
        }
        Check(Opacity(.4), $"Polling prevented the default fade ({view.Opacity})");
        await CaptureMini(window, output, "mini-faded");
        using (var image = SkiaSharp.SKBitmap.Decode(Path.Combine(output, "mini-faded.png")))
        {
            var center = image.GetPixel(image.Width / 2, image.Height / 2).Alpha;
            var map = image.GetPixel(image.Width / 4, image.Height / 4).Alpha;
            Check(center is >= 101 and <= 103 && map is >= 101 and <= 103 && image.GetPixel(0, 0).Alpha == 0,
                $"Expected 40% opacity on the rendered player and map, got {center}, {map}");
        }
        NativeShape(window, false, true);

        var player = Get<PlayerLocator>(app, "_player");
        var previous = player.Current!;
        File.AppendAllText(Path.Combine(player.Folder, previous.File), "updated");
        for (int i = 0; i < 50 && ReferenceEquals(previous, player.Current); i++) await Task.Delay(40);
        Check(!ReferenceEquals(previous, player.Current) && player.Current!.X == previous.X && Opacity(1),
            "New screenshot at the same position did not illuminate the overlay");

        numbers[0].Value = 90;
        numbers[1].Value = 1;
        numbers[2].Value = 25;
        Check(Opacity(.9) && MiniMapOptions.Load() is { AutoFade: true, ActiveOpacity: 90, HoldSeconds: 1, IdleOpacity: 25 },
            "Custom opacity or duration was not applied");
        await Task.Delay(660);
        Call(app, "TestNewestScreenshot");
        await Task.Delay(620);
        Check(Opacity(.9), "Second screenshot did not restart the hold");
        for (int i = 0; i < 35 && Opacity(.9); i++) await Task.Delay(20);
        Check(view.Opacity is > .25 and < .9, $"Missing smooth fade ({view.Opacity})");
        Call(app, "TestNewestScreenshot");
        Check(Opacity(.9), "A new position must interrupt an in-progress fade immediately");
        await Task.Delay(550);
        Call(app, "UpdateLocationStatus");
        await Task.Delay(920);
        Check(Opacity(.25), $"Redrawing a manual preview should not restart the fade ({view.Opacity})");
        toggle.IsChecked = false;
        Call(app, "TestNewestScreenshot");
        await Task.Delay(1400);
        Check(Opacity(1) && !MiniMapOptions.Load().AutoFade && numbers.All(n => !n.IsEffectivelyEnabled),
            "Disabled auto fade should stay opaque");
        controls.OfType<Button>().Single(b => b.Content as string == "恢复自动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        toggle.IsChecked = true;
        Check(Opacity(.9), "Re-enabling fade did not restore preferences");
        Console.WriteLine("PASS mini map idle opacity, polling, same-position captures, restart, interrupt and opt-out");
    }

    private static async Task CheckRestoredMiniMap(MainWindow app)
    {
        var window = Get<MiniMapWindow>(app, "_miniWindow");
        Check(Get<MiniMapOptions>(app, "_miniOptions") is { AutoFade: true, ActiveOpacity: 90, HoldSeconds: 1, IdleOpacity: 25 },
            "Fade preferences lost on restart");
        Check(window.IsVisible && window.View.Frame is { Fix: null, Pinned: null } && Math.Abs(window.Width - 360) < 1,
            "Restore did not preserve the overlay independently of player state");
        Call(app, "OpenSection", Section.MiniMap);
        await Task.Delay(150);
        Get<Control>(app, "_temporary").GetVisualDescendants().OfType<CheckBox>().First().IsChecked = false;
        Check(!window.IsVisible && !MiniMapOptions.Load().Enabled, "Failed to disable overlay");
    }
}
