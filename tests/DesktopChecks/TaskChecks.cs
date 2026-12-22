using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using TarkovMapLite;

internal static class TaskChecks
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string Postman = "59675ea386f77414b32bded2";

    public static async Task<int> Run(Window owner, string output)
    {
        var settings = Environment.GetEnvironmentVariable("TARKOVMAPLITE_SETTINGS");
        if (string.IsNullOrWhiteSpace(settings)) throw new InvalidOperationException("Isolated settings required");
        var donePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings))!, "done.json");
        if (File.Exists(donePath)) throw new InvalidOperationException("Task checks require an unused test directory");
        var checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Task panel: " + reason);
            checks++;
        }
        T Field<T>(string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;
        object? Call(string name, params object?[] args) => owner.GetType().GetMethod(name, Private)!.Invoke(owner, args);
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var canvas = Field<MapCanvas>("_canvas");
        var list = Field<ListBox>("_taskList");
        var search = Field<TextBox>("_taskSearch");
        var level = Field<TextBox>("_taskLevel");
        var model = Field<TaskBrowserModel>("_taskModel");
        var boxes = Field<Dictionary<string, ComboBox>>("_taskCombos");
        var drawer = Field<Grid>("_taskDrawer");
        var phone = new MobileState();
        TaskFilter Filter() => Field<TaskFilter>("_taskFilter");
        void Change(TaskFilter filter) => Call("ChangeTaskFilter", filter);
        void Choose(string field, string value) => boxes[field].SelectedItem = model.Options[field].Single(o => o.Value == value);
        void Send(string type, string value) => Check(Call("HandleTaskAction", new MobileAction { Type = type, Value = value }) is true, type);
        void Patch(string field, string value) => Send("setTaskFilter", JsonSerializer.Serialize(new { field, value }));
        JsonNode ReadPhone()
        {
            phone.Map = canvas.Map;
            phone.Zones = canvas.ProjectedZones;
            phone.Layer = canvas.CurrentLayer;
            Call("WriteTaskState", phone);
            phone.Flush();
            return JsonNode.Parse(phone.Json)!;
        }
        async Task Capture(string name)
        {
            await Task.Delay(240);
            owner.UpdateLayout();
            if (string.IsNullOrWhiteSpace(output)) return;
            Directory.CreateDirectory(output);
            var surface = (Control)owner.Content!;
            using var image = new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size, 1));
            image.Render(surface);
            image.Save(Path.Combine(output, name + ".png"));
        }

        var prior = Filter();
        var map = canvas.Map!.Key;
        var layer = canvas.CurrentLayer;
        var size = owner.Bounds.Size;
        // A hosted Windows VM may clamp top-level windows to a small virtual monitor.
        // Exercise both actual content layouts independently of its maximum window width.
        var workspace = (Control)owner.Content!;
        var originalWidth = workspace.Width;
        var all = new TaskFilter { Region = "all", Status = -1 };
        try
        {
            Call("OpenSection", Section.Tasks);
            workspace.Width = 1280;
            Call("SelectMap", "customs", false);
            Change(all);
            await Capture("task-list");
            var catalog = TaskQuery.Build();
            Check(list.ItemCount > 400 && list.ItemCount == catalog.Count(t => !t.IsStory), "default story isolation");
            Check(list.GetRealizedContainers().Count() is > 0 and < 60, "long lists must be virtualized");
            list.Scroll!.Offset = new Vector(0, 240);
            await Task.Delay(100);
            var offset = list.Scroll.Offset.Y;
            Call("RefreshTaskList");
            Check(offset > 0 && Math.Abs(list.Scroll.Offset.Y - offset) < 1, "refresh lost scroll position");
            Click(Field<Button>("_taskMore"));
            Choose("faction", "Any");
            Choose("kappa", "true");
            Choose("lightkeeper", "false");
            Choose("category", "撤离");
            Choose("trader", model.Find(Postman)!.TraderId);
            level.Text = "101";
            await Task.Delay(310);
            Check(Field<TextBlock>("_taskWarning").IsVisible && Filter().PlayerLevel == null, "invalid level accepted");
            level.Text = "1";
            search.Text = "邮递员  prAPor";
            search.CaretIndex = 2;
            await Task.Delay(310);
            Check(Filter().PlayerLevel == 1 && !Field<TextBlock>("_taskWarning").IsVisible &&
                model.Rows.Any(r => r.Id == Postman && r.Tags!.Contains("收集") && r.Tags.Contains("撤离")),
                "combined level, trader, category, Kappa, Lightkeeper, faction and Chinese search");
            var response = ReadPhone();
            Check(response["taskFilters"]!["search"]!.ToString() == search.Text &&
                response["taskOptions"]!["regions"]!.AsArray().Count > 10 && response["taskStates"]!.AsObject().Count > list.ItemCount,
                "desktop filters or independent map states missing on phone");
            Check(TaskFilter.Load(true, false) == (Filter() with { Search = "" }), "filter preferences stored search text");
            Send(MobileAction.SelectTask, Postman);
            Call("RefreshTaskList");
            response = ReadPhone();
            Check(canvas.Map?.Data == "customs" && canvas.SelectedTaskId == null && phone.SelectedTaskId == Postman &&
                (list.SelectedItem as MobileTask)?.Id == Postman && search.CaretIndex == 2, "refresh changed map, selection or caret");
            Check(phone.Items.Count > 0 && phone.Objectives.Any(x => x.Contains("信")) && response["wiki"]!.AsArray().Count > 0 &&
                phone.TaskDestinations.Any(m => m.Key == "factory"), "objective, item, link or destination missing on phone");
            await Capture("task-cross-map");
            Console.WriteLine($"Task layout: host {owner.Bounds.Size}, workspace {workspace.Bounds.Size}, drawer {drawer.Bounds}, map {canvas.Bounds}");
            Check(Math.Abs(workspace.Bounds.Width - 1280) < 1 && drawer.IsVisible && drawer.Bounds.X < 0 && drawer.Bounds.Width > 300 &&
                canvas.Parent is Grid mapView && Math.Abs(mapView.Margin.Right - drawer.Bounds.Width) < 1,
                "wide side drawer obscured the map controls");
            Send("jumpTaskMap", "woods");
            Check(canvas.Map?.Data == "customs", "unrelated mobile destination accepted");
            Send("jumpTaskMap", "factory");
            Check(canvas.Map?.Data == "factory" && canvas.SelectedTaskId == Postman && canvas.ProjectedZones.Any(z => z.TaskId == Postman),
                "cross-map task failed to highlight");
            if (canvas.ProjectedZones.FirstOrDefault(z => z.TaskId == Postman && z.FloorKnown) is { } target)
                Check(canvas.CurrentFloor == target.Floor, "task did not navigate to its floor");
            Call("ToggleTaskDoneOnMap", list.SelectedItem);
            ReadPhone();
            Check(File.Exists(donePath) && DoneZones.IsDone(Postman, "factory") && !DoneZones.IsDone(Postman, "customs") &&
                canvas.HiddenTasks.Contains(Postman) && canvas.SelectedTaskId == null && phone.Zones.All(z => z.TaskId != Postman) &&
                (list.SelectedItem as MobileTask)?.Tags?.Contains("本图已完成") == true, "map-specific manual completion");
            Call("ToggleTaskDoneOnMap", list.SelectedItem);
            Check(!canvas.HiddenTasks.Contains(Postman) && canvas.SelectedTaskId == Postman, "restore hidden point");
            var count = canvas.ProjectedZones.Count;
            Patch("search", "没有这种任务0000");
            response = ReadPhone();
            Check(search.Text == Filter().Search && list.SelectedItem == null && phone.SelectedTaskId == null &&
                phone.Objectives.Count == 0 && phone.Items.Count == 0 && canvas.SelectedTaskId == null &&
                Field<ScrollViewer>("_taskEmptyViewport").IsVisible, "mobile search did not clear selection");
            Check(canvas.ProjectedZones.Count == count && response["taskStates"]![Postman] != null,
                "filter changed map task states");
            Call("SelectTask", Postman);
            Check(canvas.SelectedTaskId == Postman && (list.SelectedItem as MobileTask)?.Id == Postman,
                "explicit map selection did not reveal a filtered task");
            Patch("reset", "");
            Check(Filter() == new TaskFilter() && search.Text == "" && level.Text == "", "mobile reset mismatch");
            Click(Field<Button>("_taskMore"));
            Change(all);
            const string chain = "5734758f24597738025ee253";
            Call("SearchTasks", TarkovData.ItemNames[chain]);
            var task = model.Rows.First(t => TarkovData.TaskObjectives[t.Id].Any(o => o.Items.Contains(chain)));
            Call("SelectTask", task.Id);
            Check(canvas.SpawnPoints.Count > 0 && canvas.SpawnPointLayers.Count == canvas.SpawnPoints.Count &&
                ReadPhone()["detail"]!["items"]!.AsArray().Any(i => i!["id"]!.ToString() == chain), "item search and spawn points");
            Call("SearchTasks", "邮递员");
            list.SelectedIndex = Array.FindIndex(model.Rows, t => t.Id == Postman);
            Call("CloseTaskDetails");
            Call("SelectTask", Postman);
            await Capture("task-factory");
            Check(drawer.IsVisible && canvas.SelectedTaskId == Postman, "fast reopen left the drawer hidden");
            Send(MobileAction.SelectTask, "");
            await Task.Delay(250);
            Check(!drawer.IsVisible && canvas.SelectedTaskId == null && canvas.SpawnPoints.Count == 0, "drawer close");
            Change(all);
            var story = (from s in StoryTasks.AllSeries
                         from m in MapPack.Maps
                         where StoryTasks.Zones(s.Id, m.Data).Count > 0
                         select (Series: s, Map: m)).First();
            Call("SelectMap", story.Map.Key, false);
            var storyId = StoryTasks.Zones(story.Series.Id, story.Map.Data).First().TaskId;
            Call("SelectTask", storyId);
            Check(list.SelectedItem == null && !canvas.ProjectedZones.Any(z => z.IsStory), "story opened without opt-in");
            Click(Field<Button>("_taskStoryToggle"));
            Patch("storySeries", story.Series.Id);
            Check(model.Rows.Length == story.Series.Tasks.Length && model.Rows.All(t => StoryTasks.IsTask(t.Id)) &&
                !TaskFilter.Load(true, false).ShowStory, "story filter or persistence");
            Call("SelectTask", storyId);
            Check(canvas.SelectedTaskId == storyId && canvas.ProjectedZones.Any(z => z.IsStory) &&
                ReadPhone()["taskFilters"]!["showStory"]!.GetValue<bool>(), "story selection, coordinates or phone sync");
            workspace.Width = 770;
            owner.Width = 770;
            owner.Height = 540;
            await Capture("task-compact");
            Check(Math.Abs(workspace.Bounds.Width - 770) < 1 && drawer.IsVisible && Math.Abs(drawer.Bounds.X) < 1 && list.Bounds.Height > 64 &&
                canvas.Bounds.Width > 300 && Field<Button>("_taskDrawerBack").IsVisible, "compact drawer placement");
            Patch("showStory", "false");
            Check(!canvas.ProjectedZones.Any(z => z.IsStory) && canvas.SelectedTaskId == null, "story markers survived opt-out");
            Console.WriteLine($"PASS: {checks} task browser checks");
            return checks;
        }
        finally
        {
            if (DoneZones.IsDone(Postman, "factory")) DoneZones.Toggle(Postman, "factory");
            if (File.Exists(donePath)) File.Delete(donePath);
            workspace.Width = originalWidth;
            owner.Width = size.Width;
            owner.Height = size.Height;
            Call("CloseTaskDetails");
            Call("SelectMap", map, false);
            canvas.SetLayer(layer);
            Change(prior);
            await Task.Delay(200);
        }
    }
}
