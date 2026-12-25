using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Reflection;
using System.Text.Json;
using TarkovMapLite;

internal static partial class DesktopChecks
{
    private static int _count;
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
        _count++;
    }
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, Private)!.GetValue(o)!;
    private static void Call(object o, string name, params object?[] args) => o.GetType().GetMethod(name, Private)!.Invoke(o, args);

    [STAThread]
    public static int Main(string[] args)
    {
        var output = Path.GetFullPath(args.ElementAtOrDefault(1) ?? Path.Combine(Path.GetTempPath(), "TarkovMapLite-checks"));
        Directory.CreateDirectory(output);
        if (args.FirstOrDefault() == "--upgrade")
        {
            if (args.Length != 4) throw new ArgumentException("--upgrade OUTPUT OLD_EXE NEW_EXE");
            return UpgradeProbe.Run(args[2], args[3], output).GetAwaiter().GetResult() > 0 ? 0 : 1;
        }
        var root = Path.Combine(output, "run-" + Guid.NewGuid().ToString("N"));
        var shots = Directory.CreateDirectory(Path.Combine(root, "shots")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
        Environment.SetEnvironmentVariable("TARKOVMAPLITE_SETTINGS", Path.Combine(root, "settings.json"));
        Environment.SetEnvironmentVariable("TARKOVMAPLITE_UPDATE_ROOT", Path.Combine(root, "update-cache"));
        Environment.SetEnvironmentVariable("TARKOVMAPLITE_SHOTS", shots);
        Environment.SetEnvironmentVariable("TARKOVMAPLITE_LOGS", logs);
        if (args.FirstOrDefault() == "--verify-release")
        {
            if (args.Length != 3) throw new ArgumentException("--verify-release OUTPUT PUBLISHED_EXE");
            VerifyRelease(args[2]).GetAwaiter().GetResult();
            return 0;
        }
        new UpdateSettings { AutoCheck = false }.Save();
        new MapViewSettings
        {
            MapKey = "reserve",
            Layer = "Second_Floor",
            ShowDoors = true,
            ShowLabels = true,
            ShowLoot = false,
            ShowContainers = false
        }.Save();
        PlayerLocator.SetSetting("legacy-sentinel", "保留旧偏好");
        var rc = 1;
        try
        {
            TarkovMapLite.Program.BuildAvaloniaApp().SetupWithoutStarting();
            using var quit = new CancellationTokenSource();
            Dispatcher.UIThread.Post(async () =>
            {
                MainWindow? app = null;
                try
                {
                    app = Open();
                    await Task.Delay(250);
                    if (args.FirstOrDefault() == "--editor")
                        _count += await EditorChecks.Run(app, output);
                    else await Shell(app, output, shots, logs);
                    if (args.FirstOrDefault() is not ("--shell" or "--editor"))
                    {
                        _count += await TaskChecks.Run(app, output);
                        _count += await MapChecks.Run(app, output);
                        _count += await EditorChecks.Run(app, output);
                    }
                    var overlay = Get<MiniMapWindow?>(app, "_miniWindow");
                    app.Close();
                    if (overlay != null) Check(!overlay.IsVisible, "Overlay survived main shutdown");
                    Check(PlayerLocator.GetSetting("legacy-sentinel") == "保留旧偏好", "Unknown settings lost");
                    var saved = MapViewSettings.Load();
                    app = Open();
                    await Task.Delay(180);
                    var canvas = Get<MapCanvas>(app, "_canvas");
                    Check(canvas.Map?.Key == saved.MapKey && canvas.CurrentLayer == saved.Layer, "Map/floor did not survive restart");
                    Check(Get<PlayerLocator>(app, "_player").Current == null, "Restart accepted an old screenshot");
                    if (overlay != null) await CheckRestoredMiniMap(app);
                    Console.WriteLine($"PASS {_count} Avalonia checks");
                    rc = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { if (app?.IsVisible == true) app.Close(); quit.Cancel(); }
            });
            Dispatcher.UIThread.MainLoop(quit.Token);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        return rc;
    }
    private static MainWindow Open()
    {
        var app = new MainWindow([], true)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(-5500, -5500),
            Width = 1280,
            Height = 800
        };
        app.Show();
        return app;
    }

    // The latest endpoint may take a few seconds to reflect a newly attached release.
    private static async Task VerifyRelease(string published)
    {
        var sha = UpdateFiles.Hash(published);
        using var client = new AppUpdate(new UpdateSettings());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await client.CheckAsync(new Version(0, 4, 15, 0), limit.Token);
                var offer = result.Offer;
                if (offer?.Version != AppUpdate.CurrentVersion || offer.Size != new FileInfo(published).Length)
                    throw new InvalidDataException("Latest release not ready: " + result.LatestTag);
                var payload = await client.DownloadAsync(offer, null, limit.Token);
                try
                {
                    if (payload.Sha256 != sha || UpdateFiles.Hash(payload.Payload) != sha)
                        throw new InvalidDataException("Downloaded data is different from the tested EXE");
                    Console.WriteLine($"PASS: v0.4.15 to {offer.Tag} via public latest, {offer.Size} bytes, SHA256 {sha}");
                    return;
                }
                finally { UpdateFiles.CleanSession(payload.Directory); }
            }
            catch (Exception ex) when (attempt < 6 && !limit.IsCancellationRequested)
            {
                Console.WriteLine($"Release verification attempt {attempt}: {ex.Message}");
                await Task.Delay(10000, limit.Token);
            }
        }
    }

    private static async Task Shell(MainWindow app, string output, string shots, string logs)
    {
        var canvas = Get<MapCanvas>(app, "_canvas");
        var state = Get<WorkspaceState>(app, "_state");
        var player = Get<PlayerLocator>(app, "_player");
        void Page(Section next) => Call(app, "OpenSection", next);
        async Task Save(string name)
        {
            await Task.Delay(120);
            app.UpdateLayout();
            using var b = new RenderTargetBitmap(PixelSize.FromSize(app.Bounds.Size, 1));
            b.Render(app); b.Save(Path.Combine(output, name + ".png"));
        }
        Check(app.Ready && canvas.Map?.Key == "reserve" && canvas.CurrentLayer == "Second_Floor", "Failed to restore selected map");
        Check(canvas.ShowDoors && !canvas.ShowContainers && !canvas.ShowLoot && canvas.ShowLabels, "Layer settings lost");
        Check(AppUpdate.CurrentVersion > new Version(0, 4, 15, 0) && UpdateSettings.Load().AutoCheck == false, "Legacy update preference");
        Check(state.Poll.Contains("监听中") && state.Location.Contains("截图"), "Watcher not running");
        Check(!app.GetType().Assembly.GetReferencedAssemblies().Any(a => a.Name == "System.Windows.Forms"), "Desktop still references WinForms");
        await Save("dashboard");
        Call(app, "Toggle", Section.Maps); Call(app, "Toggle", Section.Maps);
        Check(state.Panel == Section.None && !Get<Border>(app, "_panel").IsVisible, "Repeated map button did not collapse");
        Call(app, "SwitchVariant");
        Check(canvas.Map?.Key == "reserve-tiles" && canvas.CurrentFloor == 1, "Switching projection lost floor");
        Call(app, "SwitchVariant");
        var timer = Get<DispatcherTimer>(app, "_timer");
        canvas.SetLayer("");
        await Task.Delay(230);
        Page(Section.Layers);
        await Save("reserve");
        Page(Section.Tasks);
        await Save("overview");
        await OpenMiniMap(app, output);
        timer.Stop();
        var sample = "2026-11-09[13-27]_-120, -2, 50_0, 0, 0, 1_21.87 (0).png";
        var shot = Path.Combine(shots, sample);
        File.WriteAllText(shot, "sample");
        for (int i = 0; i < 50 && player.Current == null; i++) await Task.Delay(40);
        Check(player.Current?.X == -120 && canvas.PlayerPosition != null && state.Location.Contains("临时投影"), "No live preview on new screenshot");
        await CheckMiniMap(app, output);
        timer.Start();
        Call(app, "TestNewestScreenshot");
        Check(state.Location.Contains("测试预览") && app.LocationDiagnostics().Contains(sample), "Preview and diagnostic");
        Check(Get<MiniMapWindow>(app, "_miniWindow").View.Frame?.Mode == "测试", "Overlay did not flag a preview");
        var session = Directory.CreateDirectory(Path.Combine(logs, "log_2026.11.23"));
        var path = Path.Combine(session.FullName, "application_000.log");
        File.WriteAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}|Info|scene preset path:maps/laboratory_preset.bundle\n");
        await Task.Delay(35);
        File.WriteAllText(Path.Combine(shots, sample.Replace("-120, -2, 50", "-180, -2, -350")), "test");
        for (int i = 0; i < 80 && player.Current?.X != -180; i++) await Task.Delay(50);
        Check(canvas.Map?.Key == "the-lab" && canvas.PlayerMapKey == "the-lab" && player.Current?.X == -180, "Late log did not replace preview with the-lab");
        var floating = Get<MiniMapWindow>(app, "_miniWindow");
        Check(floating.View.Frame is { Map.Key: "the-lab", Fix.X: -180, Pinned: null, Mode: "" }, "Overlay did not follow new raid");
        Call(app, "SelectMap", "customs", false);
        Check(canvas.PlayerMapKey == "the-lab" && state.Location.Contains("切回"), "Marker leaked onto a different map");
        Check(floating.View.Frame?.Map.Key == "the-lab", "Overlay followed the browser instead of the player");
        Call(app, "GoToPlayer");
        Check(canvas.Map?.Key == "the-lab" && canvas.Zoom > 1, "Recenter did not return to raid map");
        File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}|Info|scene preset path:maps/icebreaker.bundle\n");
        for (var i = 0; i < 60 && canvas.Map?.Key != "icebreaker"; i++) await Task.Delay(50);
        Check(canvas.Map?.Key == "icebreaker" && canvas.CurrentLayer == "", "Missing Icebreaker scene or wrong initial deck");
        File.WriteAllText(Path.Combine(shots, sample.Replace("-120, -2, 50", "2, 40.19, 36.25")), "bridge");
        for (var i = 0; i < 60 && player.Current?.X != 2; i++) await Task.Delay(50);
        Check(canvas.CurrentLayer == "Bridge" && state.Location.Contains("舰桥"), "Ship fix did not select the bridge");
        Check(floating.View.Frame is { Layer: "Bridge", HasPosition: true } frame &&
            frame.Destination("pmc")?.Project(frame.Map) is { Name: "直升机", FloorLayer: "Helipad" }, "Mini-map lost ship or helipad");
        Call(app, "GoToPlayer");
        await Save("icebreaker-bridge");
        canvas.SetLayer("Engine_Room");
        Call(app, "PollLocation");
        Check(canvas.CurrentLayer == "Engine_Room", "Existing fix overrode manual browsing");
        Call(app, "SelectMap", "reserve", false);
        foreach (var page in new[] { Section.Maps, Section.Layers, Section.Keys, Section.Items, Section.Settings, Section.Location, Section.Updates })
        {
            Page(page);
            Check(state.Panel == page && Get<Control>(app, "_temporary") != null, "Page missing " + page);
            await Save("panel-" + page);
        }
        Page(Section.Layers);
        await Task.Delay(120);
        app.UpdateLayout();
        var layers = Get<Control>(app, "_temporary");
        var toggle = layers.GetVisualDescendants().OfType<CheckBox>().First();
        var was = canvas.ShowExtracts;
        toggle.IsChecked = !was;
        Check(canvas.ShowExtracts != was && MapViewSettings.Load().ShowExtracts != was, "Layer change not saved");
        var search = Get<TextBox>(app, "_search");
        search.Text = "邮递员";
        await Task.Delay(330);
        Check(state.Panel == Section.Search && Get<Control>(app, "_temporary").GetVisualDescendants().OfType<Button>().Any(), "Global search");
        await Save("search");
        search.Text = "";
        await Task.Delay(300);
        Check(state.Panel == Section.Layers, "Search did not restore previous panel");
        Page(Section.Mobile);
        var mobile = Get<LocalServer>(app, "_mobile");
        Check(mobile.Running && new Uri(mobile.Address).IsLoopback, "Test server must stay local");
        using (var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(mobile.Address), Timeout = TimeSpan.FromSeconds(5) })
        {
            Check((await http.GetStringAsync("/")).Contains("app.js"), "Embedded mobile page missing");
            using var data = JsonDocument.Parse(await http.GetStringAsync("api/state"));
            Check(data.RootElement.GetProperty("map").GetProperty("key").GetString() == "reserve", "Desktop map missing on mobile");
            await Save("panel-Mobile");
            using var content = new StringContent("""{"type":"setMap","value":"customs"}""", System.Text.Encoding.UTF8, "application/json");
            using var reply = await http.PostAsync("api/action", content);
            reply.EnsureSuccessStatusCode();
            for (int i = 0; i < 50 && canvas.Map?.Key != "customs"; i++) await Task.Delay(50);
            Check(canvas.Map?.Key == "customs" && mobile.Clients > 0, "Mobile change not received");
            using var sync = JsonDocument.Parse(await http.GetStringAsync("api/state"));
            Check(sync.RootElement.GetProperty("map").GetProperty("key").GetString() == "customs", "Mobile change not echoed");
            Call(app, "SelectMap", "icebreaker", false);
            using var change = new StringContent("""{"type":"setFloor","value":"Control_Room"}""", System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync("api/action", change);
            response.EnsureSuccessStatusCode();
            for (var i = 0; i < 40 && canvas.CurrentLayer != "Control_Room"; i++) await Task.Delay(50);
            var json = await http.GetStringAsync("api/state");
            using var snapshot = JsonDocument.Parse(json);
            var ship = snapshot.RootElement.GetProperty("map");
            var decks = ship.GetProperty("floors");
            Check(canvas.CurrentFloor == -6 && ship.GetProperty("floor").GetInt32() == -6 &&
                decks.GetArrayLength() == 16 && decks[0].GetProperty("n").GetString() == "医务室", "Mobile deck mismatch");
            File.WriteAllText(Path.Combine(output, "icebreaker-state.json"), json);
            var penButton = Get<Button>(app, "_penButton");
            penButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(canvas.Drawing && !Get<TextBox>(app, "_search").IsVisible, "Drawing toolbar did not open");
            var marks = canvas.Drawings!;
            Call(app, "ReadPhoneDrawing", """{"map":"customs","layer":"","op":"line","color":0,"points":[10,20]}""");
            Call(app, "ReadPhoneDrawing", """{"map":"icebreaker","layer":"Control_Room","op":"line","color":6,"points":[10,20]}""");
            Call(app, "ReadPhoneDrawing", """{"map":"icebreaker","layer":"Control_Room","op":"line","color":1,"points":[10,20,30]}""");
            Check(marks.Lines.Length == 0, "Invalid or delayed mobile edits accepted");
            using var edit = new StringContent(JsonSerializer.Serialize(new { type = "drawing",
                value = """{"map":"icebreaker","layer":"Control_Room","op":"line","color":4,"points":[460,1600,600,1590]}""" }),
                System.Text.Encoding.UTF8, "application/json");
            using var posted = await http.PostAsync("api/action", edit);
            posted.EnsureSuccessStatusCode();
            for (var i = 0; i < 40 && marks.Lines.Length == 0; i++) await Task.Delay(50);
            using var echo = JsonDocument.Parse(await http.GetStringAsync("api/state"));
            Check(marks.Lines.Single().Floor == -6 && echo.RootElement.GetProperty("drawings").GetProperty("lines")[0]
                .GetProperty("color").GetInt32() == 4, "Mobile line not echoed");
            Call(app, "GoToPlayer");
            marks.Add(canvas.Map!, new(canvas.CurrentFloor, 1, [320,2910,310,2865,365,2850,410,2880,396,2920,340,2930,320,2910]));
            marks.Add(canvas.Map!, new(canvas.CurrentFloor, 0, [550,2950,600,2980,615,3020,710,3020,748,2990]));
            marks.Add(canvas.Map!, new(canvas.CurrentFloor, 0, [713,2986,748,2990,740,3024]));
            Check(floating.View.Frame?.Markings?.Lines.Length == 4, "Floating map did not receive pen lines");
            Page(Section.None);
            await Task.Delay(160);
            await Save("drawing-tools");
            Page(Section.Mobile);
            Get<Button>(app, "_clearFloor").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(marks.Lines.Length == 1 && marks.Lines[0].Floor == -6, "Clear floor button");
            Get<Button>(app, "_undo").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(marks.Lines.Length == 4, "Undo via toolbar");
            penButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(!canvas.Drawing && marks.Lines.Length == 4, "Done discarded pen lines");
            foreach (var deck in decks.EnumerateArray())
            {
                var stem = deck.GetProperty("l").GetString();
                var bytes = await http.GetByteArrayAsync("img/icebreaker/" + (stem == "" ? "base" : stem));
                Check(bytes.Length > 1000 && bytes[0] == 137, "Mobile image missing: " + stem);
            }
        }
        Call(app, "StopMobile");
        Check(!mobile.Running && Get<TextBlock>(app, "_mobileBadge").Text == "", "Stop mobile did not clear connection status");
        search.Text = "钥匙";
        await Task.Delay(320);
        search.Text = "";
        await Task.Delay(320);
        Check(state.Panel == Section.Mobile && !mobile.Running, "Search restarted stopped mobile service");
        Call(app, "SelectMap", "reserve", false);
        app.SaveSoftwareUpdateSettings(false, "direct", "");
        Check(!UpdateSettings.Load().AutoCheck && UpdateSettings.Load().ProxyMode == "direct", "Update panel did not save settings");
        Page(Section.Tasks);
        app.Width = 770; app.Height = 540;
        await Save("narrow");
        Call(app, "SetDrawing", true);
        await Save("drawing-narrow");
        Check(Get<StackPanel>(app, "_palette").Bounds.Width >= 300, "Palette clipped in a narrow window");
        Call(app, "SetDrawing", false);
        Check(canvas.Bounds.Width > 300 && canvas.Bounds.Height > 300, "Narrow layout lost the map");
        // Reproduce a small Windows CI monitor before the independent task layout tests.
        app.Width = 1000; app.Height = 720;
        await Task.Delay(100);
    }
}
