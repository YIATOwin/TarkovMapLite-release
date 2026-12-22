using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using TarkovMapLite;
using AvPoint = Avalonia.Point;
using PointF = System.Drawing.PointF;
using Pointer = Avalonia.Input.Pointer;

internal static class EditorChecks
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    public static async Task<int> Run(Window owner, string output)
    {
        var checks = 0;
        void Check(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException("Task editor: " + reason);
            checks++;
        }

        var settings = Environment.GetEnvironmentVariable("TARKOVMAPLITE_SETTINGS");
        if (string.IsNullOrWhiteSpace(settings)) throw new InvalidOperationException("Isolated test settings required");
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings))!, $"editor-{Guid.NewGuid():N}.json");
        var prior = PlayerLocator.GetSetting("taskOverridesFile") ?? "";
        TaskEditorWindow? editor = null;
        try
        {
            PlayerLocator.SetSetting("taskOverridesFile", path);
            TaskOverrides.Save(path, TaskOverrides.Empty());
            TarkovData.ReloadTaskOverrides();
            editor = new TaskEditorWindow
            {
                Width = 1009, Height = 711,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(-5500, -5500)
            };
            var saves = 0;
            editor.Saved += () => saves++;
            editor.Show(owner);
            await Task.Delay(100);
            T Field<T>(string key) => (T)typeof(TaskEditorWindow).GetField(key, Private)!.GetValue(editor)!;
            object? Call(string key, params object?[] args) =>
                typeof(TaskEditorWindow).GetMethod(key, Private)!.Invoke(editor, args);
            void Reject(string method, params object?[] args)
            {
                var refused = false;
                try { Call(method, args); }
                catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException or System.Text.Json.JsonException)
                { refused = true; }
                Check(refused, method + " accepted invalid input");
            }
            TextBox Box(string key) => Field<TextBox>(key);
            JsonArray Patches() => Field<JsonObject>("_document")["tasks"]!.AsArray();
            JsonObject Patch() => Patches().Single()!.AsObject();
            async Task Capture(string name)
            {
                if (string.IsNullOrWhiteSpace(output)) return;
                await Task.Delay(180);
                Directory.CreateDirectory(output);
                var view = (Control)editor.Content!;
                using var image = new RenderTargetBitmap(PixelSize.FromSize(view.Bounds.Size, 1));
                image.Render(view);
                image.Save(Path.Combine(output, name + ".png"));
            }

            var tasks = Field<ListBox>("_tasks");
            var canvas = Field<MapCanvas>("_canvas");
            Check(tasks.ItemCount > 10 && canvas.Bounds.Width > 250, "catalog or viewport not loaded");
            tasks.SelectedIndex = 1;
            tasks.SelectedIndex = 2;
            Call("Flush");
            Check(Patches().Count == 0 && !Field<bool>("_dirty"), "navigation created overrides");
            var originalSource = Box("_source").Text;
            Box("_source").Text = "只修订备注";
            tasks.SelectedIndex = 3;
            Check(tasks.SelectedIndex == 3 && Box("_source").Text != "只修订备注", "task switch lost selection");
            tasks.SelectedIndex = 2;
            Check(Box("_source").Text == "只修订备注", "task switch lost draft");
            Check(Patch()["source"]?.ToString() == "只修订备注" && !Patch().ContainsKey("zones") &&
                !Patch().ContainsKey("obj") && !Patch().ContainsKey("meta"), "editing notes froze upstream fields");
            Call("ResetTask");
            Check(Patches().Count == 0 && Box("_source").Text == originalSource, "reset retained local fields");

            Call("NewTask");
            var id = Patch()["id"]!.ToString();
            Box("_name").Text = "摄像头位置测试";
            Box("_trader").Text = "58330581ace78e27b8b10cee";
            Box("_regions").Text = "reserve，lighthouse";
            Box("_level").Text = "-1";
            Reject("Flush");
            Box("_level").Text = "15";
            Field<ComboBox>("_faction").SelectedIndex = 2;
            Field<ComboBox>("_kappa").SelectedIndex = 2;
            Call("SwitchTab", 1);
            var meta = Patch()["meta"]!;
            Check(meta["MinLevel"]!.GetValue<int>() == 15 && meta["Regions"]!.AsArray().Count == 2 &&
                meta["Faction"]?.ToString() == "USEC" && meta["Kappa"]!.GetValue<bool>() == false && meta["Lightkeeper"] == null,
                "metadata or nullable flag lost");
            Call("AddObjective");
            Box("_oid").Text = "camera-1";
            Box("_description").Text = "在储备站安装一台摄像头";
            Box("_type").Text = "plantItem";
            Box("_items").Text = "one, two";
            Box("_keys").Text = "[\"key\"]";
            Reject("SwitchTab", 2);
            Box("_keys").Text = "[[\"key\"]]";
            Call("SwitchTab", 2);
            Check(Patch()["obj"]![0]!["i"]!.AsArray().Count == 2 && Patch()["obj"]![0]!["k"]![0]![0]!.ToString() == "key",
                "objective items or nested key groups lost");
            var map = Field<ComboBox>("_map");
            var floors = Field<ComboBox>("_floor");
            map.SelectedItem = MapPack.Find("reserve");
            floors.SelectedIndex = 1;
            await Task.Delay(180);
            Check(canvas.CurrentLayer.Length > 0 && canvas.Map?.Key == "reserve", "map or floor selector did not apply");
            using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var center = new AvPoint(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2);
            void Press(AvPoint position, bool right)
            {
                var props = new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                    right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
                canvas.RaiseEvent(new PointerPressedEventArgs(canvas, pointer, canvas, position, 1, props, KeyModifiers.None, 1));
            }
            Press(center, true);
            Check(canvas.EditorZones.Count == 0, "right click placed point without opt-in");
            Field<CheckBox>("_place").IsChecked = true;
            Press(center, true);
            Check(canvas.EditorZones.Count == 1 && canvas.EditorHit(new PointF((float)center.X, (float)center.Y)) == 0,
                "map click did not create a hittable point");
            var zone = Patch()["zones"]![0]!;
            Check(zone["m"]?.ToString() == "reserve" && zone["o"]?.ToString() == "camera-1" &&
                zone["t"]?.ToString() == "plantItem" && zone["point"]!.GetValue<bool>() && zone["p"]!.AsArray().Count == 4 &&
                zone["f"]!.GetValue<int>() == canvas.CurrentFloor, "point lost map, floor or objective");
            Press(center, false);
            var to = center + new Vector(32, 17);
            var move = new PointerEventArgs(InputElement.PointerMovedEvent, canvas, pointer, canvas, to, 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None);
            // Odd-sized viewports have a half-DIP center. Win32 snaps through screen
            // pixels, so compare the saved center to the delivered pointer location.
            var actual = move.GetPosition(canvas);
            Check(Math.Max(Math.Abs(actual.X - to.X), Math.Abs(actual.Y - to.Y)) * editor.RenderScaling <= 1,
                "pointer moved by more than one pixel per axis");
            canvas.RaiseEvent(move);
            canvas.RaiseEvent(new PointerReleasedEventArgs(canvas, pointer, canvas, to, 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Call("Flush");
            var expected = canvas.WorldAt(new PointF((float)actual.X, (float)actual.Y));
            var polygon = Patch()["zones"]![0]!["p"]!.AsArray();
            Check(Math.Abs(polygon.Average(v => v![0]!.GetValue<double>()) - expected.X) < .001 &&
                Math.Abs(polygon.Average(v => v![1]!.GetValue<double>()) - expected.Y) < .001,
                "pointer drag did not update world coordinates");
            await Capture("editor-area");
            Call("AddVertex");
            Check(Patch()["zones"]![0]!["p"]!.AsArray().Count == 5 && !Patch()["zones"]![0]!["point"]!.GetValue<bool>(),
                "adding a vertex did not convert point to area");
            Call("DeleteVertex", 4);
            Call("DeleteVertex", 3);
            Reject("DeleteVertex", 2);
            var inputs = Field<List<(TextBox X, TextBox Z)>>("_vertexInputs");
            inputs[0].X.Text = "NaN";
            Reject("Flush");
            inputs[0].X.Text = "12.25";
            Box("_zoneFloor").Text = "-1";
            Field<CheckBox>("_known").IsChecked = false;
            Call("Flush");
            zone = Patch()["zones"]![0]!;
            Check(zone["p"]![0]![0]!.GetValue<double>() == 12.25 && zone["f"]!.GetValue<int>() == -1 &&
                !zone["floorKnown"]!.GetValue<bool>(), "vertex or floor values did not commit");
            Call("SwitchTab", 1);
            Box("_oid").Text = "camera-renamed";
            Call("Flush");
            Check(Patch()["zones"]![0]!["o"]!.ToString() == "camera-renamed", "point link not updated after objective rename");
            await Capture("editor-objectives");
            Call("SwitchTab", 3);
            var json = Box("_json");
            var savedJson = json.Text!;
            json.Text = "invalid";
            Reject("SwitchTab", 0);
            Reject("ApplyJson");
            Check(TaskOverrides.Read()["tasks"]!.AsArray().Count == 0, "invalid JSON replaced disk data");
            json.Text = savedJson.Replace("摄像头位置测试", "手动摄像头任务");
            Call("ApplyJson");
            Check(Patch()["name"]?.ToString() == "手动摄像头任务", "JSON draft not applied");
            Check(await (Task<bool>)Call("Save", false)! && saves == 1 && File.Exists(path + ".bak"), "save or backup not completed");
            Check(TarkovData.TaskNames[id] == "手动摄像头任务" && tasks.SelectedItem?.ToString() == TarkovData.TaskNames[id] &&
                TarkovData.TaskMetadata[id].Lightkeeper == null && TarkovData.ZonesByMap["reserve"].Any(z => z.TaskId == id),
                "saved override not applied or unknown metadata changed");
            await Capture("editor-task");
            editor.Width = 960;
            editor.Height = 560;
            await Task.Delay(160);
            Check(canvas.Bounds.Width > 250 && canvas.Bounds.Height > 220, "small window has no usable map viewport");
            await Capture("editor-small");
            Box("_search").Text = id;
            await Task.Delay(350);
            Check(tasks.ItemCount == 1 && tasks.SelectedItem!.ToString() == "手动摄像头任务", "search by game ID failed");
            Call("DeleteZone");
            Check(await (Task<bool>)Call("Save", false)! && !TarkovData.ZonesByMap.Values.SelectMany(z => z).Any(z => z.TaskId == id),
                "explicit removal resurrected an obsolete marker");
            Call("ResetTask");
            Check(Patches().Count == 0 && await (Task<bool>)Call("Save", false)! && !TarkovData.TaskNames.ContainsKey(id),
                "reset did not remove local-only task");
            Console.WriteLine($"PASS: {checks} native task editor checks");
            return checks;
        }
        finally
        {
            if (editor != null)
            {
                typeof(TaskEditorWindow).GetField("_canClose", Private)!.SetValue(editor, true);
                editor.Close();
            }
            PlayerLocator.SetSetting("taskOverridesFile", prior);
            TarkovData.ReloadTaskOverrides();
            foreach (var item in new[] { path, path + ".tmp", path + ".bak" }) if (File.Exists(item)) File.Delete(item);
        }
    }
}
