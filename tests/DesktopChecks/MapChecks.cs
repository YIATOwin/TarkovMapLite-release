using System.Drawing;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using TarkovMapLite;
using Av = Avalonia;
using Pointer = Avalonia.Input.Pointer;

internal static class MapChecks
{
    public static async Task<int> Run(Window owner, string output)
    {
        var checks = 0;
        void Check(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException("Map canvas: " + reason);
            checks++;
        }

        using var canvas = new MapCanvas();
        var host = new Window
        {
            Width = 900,
            Height = 650,
            Content = canvas,
            Title = "Map rendering checks",
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new Av.PixelPoint(-6000, -6000),
            ShowInTaskbar = false,
            ShowActivated = false
        };
        T Field<T>(string name) => (T)typeof(MapCanvas).GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(canvas)!;
        var cache = Field<MapRenderCache>("_tiles");
        try
        {
            host.Show(owner);
            await Task.Delay(100);
            var size = Av.PixelSize.FromSize(canvas.Bounds.Size, 1);
            Check(size.Width > 450 && size.Height > 400, "window failed to lay out");
            var center = new PointF((float)canvas.Bounds.Width / 2, (float)canvas.Bounds.Height / 2);
            if (!string.IsNullOrWhiteSpace(output)) Directory.CreateDirectory(output);

            byte[] Render(string? capture = null)
            {
                host.UpdateLayout();
                using var target = new RenderTargetBitmap(size);
                target.Render(canvas);
                if (capture != null && !string.IsNullOrWhiteSpace(output))
                    target.Save(Path.Combine(output, capture + ".png"));

                // Exclude floor controls, zoom and axes. A new button selection alone must not pass.
                var interior = new Av.PixelRect(86, 8, size.Width - 172, size.Height - 16);
                var stride = interior.Width * 4;
                var pixels = GC.AllocateArray<byte>(stride * interior.Height, pinned: true);
                target.CopyPixels(interior, System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0),
                    pixels.Length, stride);
                return pixels;
            }

            static bool Near(PointF a, PointF b) => Math.Abs(a.X - b.X) < .02 && Math.Abs(a.Y - b.Y) < .02;
            // Load the entire inventory through the actual Avalonia custom draw operation.
            var renders = 0;
            foreach (var map in MapPack.Maps)
            {
                var images = new HashSet<string>();
                foreach (var layer in new[] { "" }.Concat(map.Layers.Select(l => l.SvgLayer)))
                {
                    canvas.SetMap(map, map.DisplayName);
                    canvas.SetLayer(layer);
                    var pixels = Render();
                    var id = map.Key + "/" + layer;
                    Check(cache.Count >= (layer == "" ? 1 : 2), id + " image not loaded");
                    Check(cache.Count <= 2 || cache.PixelBytes <= 120L * 1024 * 1024, id + " cache exceeded budget");
                    Check(Enumerable.Range(0, pixels.Length / 2048).Select(i => pixels[i * 2048])
                        .Distinct().Take(3).Count() > 2, id + " blank map");
                    Check(images.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))),
                        id + " duplicate map content");
                    foreach (var (key, _, _, box) in canvas.FloorButtons())
                        Check(canvas.FloorAt(new(box.Left + 3, box.Bottom - 1)) == key, id + " floor button miss");
                    renders++;
                }
            }

            var reserve = MapPack.Find("reserve")!;
            canvas.SetMap(reserve, reserve.DisplayName);
            var basePixels = Render();
            var world = canvas.WorldAt(center);
            Check(Near(center, canvas.ScreenAt(world)), "world/screen round trip");
            var anchor = new Point(280, 201);
            var before = canvas.WorldAt(anchor);
            canvas.ZoomBy(2, anchor);
            Check(Near(anchor, canvas.ScreenAt(before)), "cursor zoom moved anchor");

            using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            void Press(PointF p, int clicks = 1)
            {
                var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                canvas.RaiseEvent(new PointerPressedEventArgs(canvas, pointer, canvas, new(p.X, p.Y), 1, props, KeyModifiers.None, clicks));
            }
            void Release(PointF p) => canvas.RaiseEvent(new PointerReleasedEventArgs(canvas, pointer, canvas, new(p.X, p.Y), 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            void Drag(PointF p) => canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, canvas, pointer, canvas, new(p.X, p.Y), 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            Press(anchor);
            var to = new PointF(anchor.X + 31, anchor.Y + 16);
            Drag(to);
            Release(to);
            Check(Near(to, canvas.ScreenAt(before)), "pointer drag did not pan map");
            Press(center, 2);
            Release(center);
            Check(canvas.Zoom == 1 && Near(center, canvas.ScreenAt(world)), "double-click reset failed");

            var sketches = new MapDrawings();
            var page = sketches.For(reserve);
            canvas.Drawings = page;
            page.Editing = true;
            canvas.PenColor = 3;
            var end = new PointF(center.X + 50, center.Y + 35);
            Press(center); Drag(new(center.X + 22, center.Y - 24)); Release(end);
            Check(!canvas.InStroke && page.Lines.Length == 1 && page.Lines[0].Color == 3 &&
                page.Lines[0].Floor == 0 && page.Lines[0].Points.Length == 6, "pen did not commit one stroke");
            var line = page.Lines[0].Points;
            Check(Near(center, canvas.ScreenAt(new(line[0], line[1]))) &&
                Near(end, canvas.ScreenAt(new(line[4], line[5]))), "drawing moved the canvas");
            Check(!Render("drawing-active").SequenceEqual(basePixels), "drawing not rendered");
            var tiles = MapPack.Find("reserve-tiles")!;
            var pixelsOnTiles = page.Snapshot(tiles).Lines.Single().Points;
            var back = MapPack.FromImage(tiles, pixelsOnTiles[0], pixelsOnTiles[1]);
            Check(sketches.For(tiles) == page && Near(new((float)back.X, (float)back.Z), world), "variant lost drawing coordinates");
            var other = sketches.For(MapPack.Find("customs")!);
            Check(other.Lines.Length == 0 && !other.Editing && !other.CanUndo, "map histories shared");
            Press(center); Drag(end); canvas.CancelStroke(); Release(end);
            Check(page.Lines.Length == 1, "cancel committed partial line");
            canvas.SetLayer("Bunkers");
            canvas.RefreshDrawing();
            canvas.PenColor = 1;
            Press(end, 2); Drag(center); Release(center);
            Check(page.Lines.Length == 2 && page.Lines[1].Floor == -1 && page.Lines[1].Color == 1,
                "wrong drawing deck / color");
            Render("drawing-floor");
            page.ClearFloor(-1);
            Check(page.Lines.Length == 1 && page.Lines[0].Floor == 0, "clear removed other floors");
            page.Undo(); Check(page.Lines.Length == 2, "undo clear");
            page.Redo(); Check(page.Lines.Length == 1, "redo clear");
            page.Undo(); page.Undo();
            Press(end); Release(end);
            Check(page.Lines.Length == 2 && !page.CanRedo, "branch edit did not discard redo");
            page.Show(false);
            Check(!page.Editing && page.Snapshot(reserve).Lines.Length == 0 && other.Visible, "per-map visibility");
            sketches.Flush();
            var restored = new MapDrawings().For(reserve);
            Check(!restored.Visible && restored.Lines.Length == 2 && restored.Lines[0].Points.SequenceEqual(line),
                "lost saved map drawings");
            page.Show(true); page.ClearFloor(-1); page.ClearFloor(0); sketches.Flush();
            canvas.Drawings = null;
            canvas.SetMap(reserve, reserve.DisplayName);
            Check(basePixels.SequenceEqual(Render()), "cleared drawings left pixels");

            var basement = canvas.FloorButtons().Single(b => b.Floor == -1);
            canvas.FloorRequested += canvas.SetLayer;
            Press(new(basement.Box.X + 4, basement.Box.Y + 4));
            Check(canvas.CurrentLayer == basement.Layer && Field<object?>("_oldScene") != null, "floor transition did not start");
            Check(canvas.ShowFloor(1) && canvas.CurrentFloor == 1, "rapid floor change");
            await Task.Delay(280);
            Check(Field<object?>("_oldScene") == null && Field<object?>("_newScene") == null, "transition leaked scenes");
            Check(!basePixels.SequenceEqual(Render("map-reserve-upper")), "animated floor not displayed");
            canvas.SetLayer("unknown");
            Check(canvas.CurrentFloor == 1 && !canvas.ShowFloor(999), "invalid floor accepted");
            canvas.SetMap(reserve, reserve.DisplayName);
            canvas.ShowContainers = true;
            canvas.ShowLoot = true;
            Check(!basePixels.SequenceEqual(Render("map-loot")), "loot and containers invisible");
            canvas.HiddenContainerKinds.UnionWith(MapMarkers.KindsByCount().Select(k => k.Kind));
            canvas.HiddenLootKinds.UnionWith(LootKinds.All.Select(k => k.Bit));
            Check(basePixels.SequenceEqual(Render()), "hidden categories still drawn");
            canvas.ShowContainers = canvas.ShowLoot = false;
            canvas.ShowLabels = true;
            canvas.Extracts = TarkovData.Extracts.GetValueOrDefault(reserve.Data)?.Select(m => m.Project(reserve)).ToList() ?? [];
            canvas.Transits = TarkovData.Transits.GetValueOrDefault(reserve.Data)?.Select(m => m.Project(reserve)).ToList() ?? [];
            (canvas.Doors, canvas.Switches) = MapDoors.For(reserve);
            canvas.ShowDoors = canvas.ShowSwitches = canvas.ShowSpawns = canvas.ShowHazards = canvas.ShowStatics = true;
            Check(!basePixels.SequenceEqual(Render("map-markers")), "map markers invisible");
            canvas.ShowLabels = canvas.ShowExtracts = canvas.ShowDoors = canvas.ShowSwitches = false;
            canvas.ShowSpawns = canvas.ShowHazards = canvas.ShowStatics = false;

            canvas.PlayerMapKey = "customs";
            canvas.PlayerPosition = new((float)reserve.ViewBoxWidth / 2, (float)reserve.ViewBoxHeight / 2);
            canvas.PlayerForward = new(1, 0);
            canvas.PlayerFloor = 1;
            Check(!canvas.CenterPlayer() && basePixels.SequenceEqual(Render()), "player leaked onto unrelated map");
            canvas.PlayerMapKey = "reserve";
            var ghost = Render();
            Check(!basePixels.SequenceEqual(ghost), "off-floor player invisible");
            Check(canvas.CenterPlayer() && canvas.CurrentFloor == 1 && canvas.Zoom > 1 &&
                Near(center, canvas.ScreenAt(world)), "player recenter or floor selection");
            Render("map-player");
            var pulse = canvas.GetVisualChildren().Single();
            Check(pulse.Bounds.Width < 100 && Math.Abs(pulse.Bounds.Center.X - center.X) < 1 &&
                Math.Abs(pulse.Bounds.Center.Y - center.Y) < 1, "player animation does not have compact local bounds");

            canvas.PlayerPosition = null;
            canvas.SetMap(reserve, reserve.DisplayName);
            canvas.Doors = [new DoorMarker { Name = "测试门", KeyName = "测试钥匙", Screen = new((float)reserve.ViewBoxWidth / 2, (float)reserve.ViewBoxHeight / 2), World = world }];
            canvas.ShowDoors = true;
            var copies = new List<string>();
            canvas.CopyRequested += copies.Add;
            Press(center);
            Release(center);
            Check(copies.SequenceEqual(["测试钥匙"]), "door click didn't copy key name");
            Press(center);
            Drag(to);
            Release(to);
            Check(copies.Count == 1, "pan copied door key");
            canvas.Fit();
            canvas.ShowDoors = false;

            ZoneShape Story(float delta) => new()
            {
                TaskId = "story-check",
                TaskName = "本层目标",
                Type = "visit",
                IsStory = true,
                WorldPoints = [new(world.X + delta - 5, world.Y - 5), new(world.X + delta + 5, world.Y - 5),
                    new(world.X + delta + 5, world.Y + 5), new(world.X + delta - 5, world.Y + 5)]
            };
            var requested = new List<string>();
            canvas.TaskRequested += requested.Add;
            canvas.Zones = [Story(0), Story(120)];
            Check(basePixels.SequenceEqual(Render()), "opt-in story appeared by default");
            Press(center);
            Release(center);
            Check(requested.Count == 0, "invisible story opened");
            canvas.ShowStory = true;
            canvas.SelectedTaskId = "story-check";
            Check(canvas.ZoneAt(Point.Round(center))?.TaskId == "story-check", "projected task hit-test");
            Check(!basePixels.SequenceEqual(Render("map-task")), "selected story missing");
            Press(center);
            Release(center);
            Check(requested.SequenceEqual(["story-check"]), "task marker didn't open details");
            var label = Field<List<(ZoneShape Zone, RectangleF Box)>>("_taskHits").First(t => t.Box.Width > 25).Box;
            var labelPt = new PointF(label.Left + label.Width / 2, label.Top + label.Height / 2);
            Press(labelPt);
            Release(labelPt);
            Check(requested.Count == 2 && requested.Last() == "story-check", "task label didn't open details");
            canvas.ShowDoors = true;
            Press(center);
            Release(center);
            Check(copies.Count == 2 && requested.Count == 2, "door click opened overlapping task");
            canvas.ShowDoors = false;
            Press(center);
            Drag(to);
            Release(to);
            Check(requested.Count == 2, "pan opened task");
            canvas.Fit();
            Render();
            canvas.HiddenTasks.Add("story-check");
            Press(labelPt);
            Release(labelPt);
            Check(requested.Count == 2, "stale label hit after filtering");
            Check(basePixels.SequenceEqual(Render()), "hidden story still visible");
            canvas.Zones = [];

            canvas.EditorEnabled = true;
            canvas.EditorZones = [new("reserve", 0, Story(0).WorldPoints)];
            Check(canvas.EditorHit(center) == 0 && !basePixels.SequenceEqual(Render("map-editor")), "editor geometry not drawn");
            PointF? moved = null;
            canvas.EditorMoved += (i, p) => { if (i == 0) moved = p; };
            Press(center);
            Drag(to);
            Release(to);
            Check(moved is { } value && Near(to, canvas.ScreenAt(value)), "editor drag did not project coordinates");
            canvas.EditorEnabled = false;
            canvas.EditorZones.Clear();
            canvas.Height = 440;
            canvas.Width = 348;
            host.UpdateLayout();
            Check(canvas.FloorButtons().Max(b => b.Box.Bottom) + 4 < canvas.Bounds.Height - 182,
                "compact floor buttons overlap zoom controls");
            var ice = MapPack.Find("icebreaker")!;
            canvas.SetMap(ice, ice.DisplayName);
            var buttons = canvas.FloorButtons().ToArray();
            Check(buttons.Length == 16 && buttons.All(b => b.Box.Left > 0 && b.Box.Bottom < canvas.Bounds.Height - 182
                && canvas.FloorAt(new(b.Box.Left + 2, b.Box.Top + 3)) == b.Layer), "Compact ship deck rail");
            Check(TaskMetadata.RegionKey("69af492a4819ea4ba10a69c5") == ice.Data, "Ship ID mapping");
            var markers = MapMarkers.For(ice);
            Check(markers.Spawns.Count == 56 && markers.Loose.Count == 78 && markers.Spawns.All(s => s.FloorLayer != null)
                && markers.Loose.All(p => p.FloorLayer != null), "Ship point heights");
            var doors = MapDoors.For(ice).Doors;
            Check(doors.Count == 11 && doors.All(d => d.FloorLayer != null), "Ship door heights");
            var exit = TarkovData.Extracts[ice.Data].Single().Project(ice);
            Check(exit.FloorLayer == "Helipad" && Near(exit.Screen, new(505.28f, 463.28f)), "Helipad misaligned");
            var heights = new[] { 2, 4, 7, 10, 12, 16, 18.4, 21, 24, 27, 30, 32, 35, 38, 41, 45 };
            foreach (var (deck, _, number, _) in buttons)
            {
                Check(TarkovData.FloorOfHeight(ice.Data, 0, 0, heights[number + 6]) == number &&
                    canvas.ShowFloor(number) && canvas.CurrentLayer == deck, "Ship deck selection " + deck);
            }
            canvas.SetMap(null, "");
            Check(cache.Count == 0 && cache.PixelBytes == 0, "shutdown retained decoded maps");
            Console.WriteLine($"PASS: {checks} Avalonia map checks ({renders} floor renders, input, animation, markers, editor, cache).");
            return checks;
        }
        finally { host.Close(); }
    }
}
