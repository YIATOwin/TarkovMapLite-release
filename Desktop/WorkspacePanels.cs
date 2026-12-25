using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Drawing.Imaging;
using static TarkovMapLite.Chrome;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using Image = Avalonia.Controls.Image;
using Color = System.Drawing.Color;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string, Bitmap> _icons = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock _layerSummary = Note("");
    private static Button Wide(Button b)
    {
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        return b;
    }
    private static Button ListRow(string label, string subtitle, Action click, Control? leading = null, bool selected = false)
    {
        var title = Text(label, 13, selected ? Sand : Main, true);
        var column = Stack(title);
        if (subtitle.Length > 0) column.Children.Add(Text(subtitle, 11.5, Muted));
        column.Spacing = 3;
        var tail = Chrome.Icon(selected ? "check" : "next", 16, selected ? Sand : Muted);
        var row = leading == null ? GridOf("*,Auto", column, tail) : GridOf("Auto,*,Auto", leading, column, tail);
        var b = Wide(Btn(row, click, selected ? "selected" : "ghost"));
        b.Padding = new Thickness(9, 9); b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTip.SetTip(b, label);
        return b;
    }

    private static Control Filtered(string prompt, Action<StackPanel, string> fill)
    {
        var search = new TextBox { Watermark = prompt, Margin = new Thickness(16, 0, 16, 12) };
        var list = Stack(); list.Spacing = 3;
        string? last = null;
        void Rebuild()
        {
            var query = search.Text?.Trim() ?? "";
            if (query == last) return;
            last = query;
            list.Children.Clear();
            fill(list, query);
            if (list.Children.Count == 0) list.Children.Add(Note("没有匹配的结果"));
        }
        Rebuild();
        search.TextChanged += (_, _) => Rebuild();
        return new Grid { RowDefinitions = new("Auto,*"), Children = { search, At(Scroll(list), 0, 1) } };
    }

    private Control BuildMaps() => Filtered("输入地图名或英文名", (list, query) =>
    {
        var maps = MapPack.Maps.Where(m => !string.IsNullOrEmpty(m.DisplayName) && m.VariantOf.Length == 0);
        foreach (var map in maps.Where(m => Match(m.DisplayName + " " + m.Key, query)))
        {
            var active = TarkovData.ZonesByMap.GetValueOrDefault(map.Data)?.Select(z => z.TaskId).Distinct().Count(id => _log.StateOf(id) == TaskState.Started) ?? 0;
            var selected = map.Data == CurrentMap?.Data;
            var hint = active > 0 ? $"{active} 个进行中任务" : map.Key.Replace('-', ' ');
            var item = ListRow(map.DisplayName, hint, () =>
            {
                if (!selected) SelectMap(map.Key);
                OpenSection(Section.None);
            }, Chrome.Icon("maps", 19, selected ? Sand : Muted), selected);
            list.Children.Add(item);
        }
    });

    private Control BuildLayers()
    {
        _layerSummary = Note("");
        UpdateLayerSummary();
        var list = Stack(Heading("基础标记")); list.Spacing = 5;
        list.Children.Insert(0, _layerSummary);
        void Apply()
        {
            _canvas.InvalidateVisual();
            SaveViewSettings();
            UpdateLayerSummary();
        }
        CheckBox Entry(string label, LayerIcon kind, Color color, bool on, Action<bool> set)
        {
            var check = Check(label, on, value => { set(value); Apply(); });
            check.Content = Row(MarkerImage(kind, color), Text(label));
            check.HorizontalAlignment = HorizontalAlignment.Stretch;
            check.MinHeight = 34;
            return check;
        }
        void Add(string label, LayerIcon id, Color color, bool on, Action<bool> set) =>
            list.Children.Add(Entry(label, id, color, on, set));
        Add("撤离点与转移点", LayerIcon.Extract, UiTokens.Ok, _canvas.ShowExtracts, v => _canvas.ShowExtracts = v);
        Add("地名", LayerIcon.Label, UiTokens.TextMain, _canvas.ShowLabels, v => _canvas.ShowLabels = v);
        Add("BTR 站点", LayerIcon.Btr, UiTokens.Transport, _canvas.ShowBtr, v => _canvas.ShowBtr = v);
        Add("门锁", LayerIcon.Door, UiTokens.Warn, _canvas.ShowDoors, v => _canvas.ShowDoors = v);
        Add("闸点", LayerIcon.Switch, UiTokens.SwitchMarker, _canvas.ShowSwitches, v => _canvas.ShowSwitches = v);
        Add("出生点", LayerIcon.Spawn, UiTokens.PlayerSpawn, _canvas.ShowSpawns, v => _canvas.ShowSpawns = v);
        Add("危险区", LayerIcon.Hazard, UiTokens.Danger, _canvas.ShowHazards, v => _canvas.ShowHazards = v);
        Add("固定武器", LayerIcon.Weapon, UiTokens.TextMain, _canvas.ShowStatics, v => _canvas.ShowStatics = v);
        _showDrawings = Check("手绘标记", _canvas.Drawings?.Visible != false, value => _canvas.Drawings?.Show(value));
        _showDrawings.Content = Row(Chrome.Icon("pen", 18, Sand), Text("手绘标记（本图）"));
        list.Children.Add(_showDrawings);
        list.Children.Add(Rule()); list.Children.Add(Heading("物资与容器"));
        void Group<T>(string label, LayerIcon glyph, IEnumerable<(T Key, string Name, LayerIcon Icon, Color Color)> source, HashSet<T> hidden, Action<bool> visibility)
        {
            var values = source.ToArray();
            var children = Stack(); children.Spacing = 3; children.Margin = new Thickness(10, 0, 0, 6);
            bool syncing = false;
            var boxes = new List<CheckBox>();
            var count = Text("", 11, Muted);
            var toggle = Check("", false, _ => { });
            void Sync()
            {
                syncing = true;
                var enabled = values.Count(v => !hidden.Contains(v.Key));
                toggle.IsChecked = enabled == 0 ? false : enabled == values.Length ? true : null;
                count.Text = $"{enabled} / {values.Length}";
                for (int i = 0; i < boxes.Count; i++) boxes[i].IsChecked = !hidden.Contains(values[i].Key);
                visibility(enabled > 0);
                syncing = false;
            }
            void SetAll(bool value)
            {
                if (value) hidden.Clear(); else hidden.UnionWith(values.Select(v => v.Key));
                Sync(); Apply();
            }
            toggle.IsCheckedChanged += (_, _) => { if (!syncing) SetAll(toggle.IsChecked == true); };
            children.Children.Add(GridOf("*,*", Wide(Btn("全部显示", () => SetAll(true))), Wide(Btn("全部隐藏", () => SetAll(false)))));
            foreach (var v in values)
            {
                var child = Check(v.Name, !hidden.Contains(v.Key), on =>
                {
                    if (syncing) return;
                    if (on) hidden.Remove(v.Key); else hidden.Add(v.Key);
                    Sync(); Apply();
                });
                child.Content = Row(MarkerImage(v.Icon, v.Color), Text(v.Name, 12));
                boxes.Add(child); children.Children.Add(child);
            }
            Sync();
            var expander = new Expander
            {
                Header = Row(MarkerImage(glyph, UiTokens.Accent), Text(label), count),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = children
            };
            toggle.VerticalAlignment = VerticalAlignment.Top; toggle.Margin = new Thickness(0, 6, 0, 0);
            list.Children.Add(GridOf("Auto,*", toggle, expander));
        }
        Group("散落物资", LayerIcon.Loot, LootKinds.All.Select(v => (v.Bit, v.Name, MarkerIcons.Loot(v.Bit), v.Color)),
            _canvas.HiddenLootKinds, v => _canvas.ShowLoot = v);
        Group("容器", LayerIcon.Container, MapMarkers.KindsByCount().Select(v =>
            (v.Kind, ContainerKinds.NameOf(v.Kind), MarkerIcons.Container(v.Kind), ContainerKinds.Resolve(v.Kind).Color)),
            _canvas.HiddenContainerKinds, v => _canvas.ShowContainers = v);
        list.Children.Add(Rule()); list.Children.Add(Heading("任务标记"));
        Add("仅显示进行中的任务区域", LayerIcon.Label, UiTokens.TextDim, _canvas.OnlyActive, v =>
        {
            _canvas.OnlyActive = v; _viewSettings.OnlyActive = v;
        });
        list.Children.Add(Note("独立于任务列表筛选。主线点位需在任务面板中手动开启。"));
        list.Children.Add(Wide(Btn("清空手动完成标记", async () =>
        {
            var n = DoneZones.Count;
            if (n == 0) { ShowToast("没有手动标记"); return; }
            if (!await Confirm("清空手动标记", $"将清除所有地图上的 {n} 个手动完成标记。游戏日志中的任务进度会保留。", "清空标记")) return;
            DoneZones.ClearAll(); ApplyMap(); ShowToast("已清空手动标记");
        })));
        return Scroll(list);
    }

    private void UpdateLayerSummary()
    {
        var label = CurrentMap?.Layers.FirstOrDefault(l => l.SvgLayer == _canvas.CurrentLayer)?.Name ?? CurrentMap?.BaseLabel ?? "地面";
        _layerSummary.Text = $"{CurrentMap?.DisplayName}  ·  {MapCanvas.FloorLabel(label)}";
    }

    private Control MarkerImage(LayerIcon id, Color color)
    {
        string key = $"{id}-{color.ToArgb()}";
        if (!_icons.TryGetValue(key, out var icon))
        {
            using var source = MarkerIcons.Create(id, color, 40);
            using var stream = new MemoryStream();
            source.Save(stream, ImageFormat.Png); stream.Position = 0;
            _icons[key] = icon = new Bitmap(stream);
        }
        return new Image { Source = icon, Width = 20, Height = 20 };
    }

    private Control DoorImage(string key)
    {
        if (KeyCatalog.Find(key)?.IconPath is { Length: > 0 } path)
        {
            if (!_icons.TryGetValue(path, out var bmp))
            {
                using var stream = Assets.Open(path);
                if (stream != null) _icons[path] = bmp = Bitmap.DecodeToWidth(stream, 56);
            }
            if (bmp != null) return new Image { Source = bmp, Width = 36, Height = 36 };
        }
        return Chrome.Icon("keys", 22, Sand);
    }
    private void FocusDoor(DoorMarker door)
    {
        _canvas.ShowDoors = true;
        if (door.FloorLayer != null) _canvas.SetLayer(door.FloorLayer);
        _canvas.FocusWorld(door.World);
        SaveViewSettings();
    }

    private Control BuildKeys() => Filtered("按钥匙名称查找", (list, query) =>
    {
        var groups = _canvas.Doors.Where(d => !string.IsNullOrWhiteSpace(d.KeyName))
            .GroupBy(d => MapDoors.DoorLabel(d.KeyName), StringComparer.OrdinalIgnoreCase)
            .Where(g => Match(g.Key, query)).OrderBy(g => g.Key, StringComparer.CurrentCulture);
        foreach (var group in groups)
        {
            var doors = group.ToArray(); int i = 0;
            var locate = ListRow(group.Key, doors.Length > 1 ? $"共 {doors.Length} 把门锁 · 点击依次定位" : "定位门锁", () =>
                FocusDoor(doors[i++ % doors.Length]), DoorImage(group.Key));
            list.Children.Add(GridOf("*,Auto", locate, IconBtn("copy", () => CopyText(group.Key), "复制钥匙名")));
        }
        if (list.Children.Count == 0 && query == "") list.Children.Add(Note("本图没有收录需要钥匙的门锁。"));
    });

    private Control BuildItems() => Filtered("查找任务物品和钥匙", (list, query) =>
    {
        var perMap = TarkovData.SpawnPoints.GetValueOrDefault(CurrentMap?.Data ?? "");
        var rows = TarkovData.ItemNames.Where(v => Match(v.Value, query))
            .OrderByDescending(v => perMap?.ContainsKey(v.Key) == true).ThenBy(v => v.Value).ToArray();
        if (rows.Length == 0) return;
        list.Children.Add(Note($"共 {rows.Length} 种物品，优先显示本图有候选刷新点的物品。"));
        int next = 0;
        var more = Wide(new Button { Content = "显示更多" }); more.Click += (_, _) => AddPage();
        void AddPage()
        {
            list.Children.Remove(more);
            var end = Math.Min(rows.Length, next + 20);
            while (next < end)
            {
                var item = rows[next++];
                list.Children.Add(ItemRow(item.Key, item.Value, perMap?.GetValueOrDefault(item.Key)));
            }
            if (next < rows.Length) list.Children.Add(more);
        }
        AddPage();
    });

    private Control ItemRow(string id, string name, List<PointF>? points)
    {
        int i = 0;
        var row = ListRow(name, points is { Count: > 0 } ? $"{points.Count} 个候选点 · 点击依次定位" : "查找相关任务", () =>
        {
            if (points is not { Count: > 0 }) { OpenSection(Section.Tasks); SearchTasks(name); return; }
            var world = points[i++ % points.Count];
            if (CurrentMap is { } map && PointHeights.LayerAt(map, "loose", world.X, world.Y) is { } layer) _canvas.SetLayer(layer);
            _canvas.FocusWorld(world);
        }, TaskItemIcon(id));
        return GridOf("*,Auto", row, IconBtn("copy", () => CopyText(name), "复制物品名"));
    }

    private void SearchNow()
    {
        if (_closed || !_started) return;
        if (string.IsNullOrWhiteSpace(_search.Text))
        {
            // Restore navigation only. Returning to a stopped phone panel must not start a server.
            if (_state.Panel == Section.Search) _state.Panel = _lastPage;
            return;
        }
        if (_state.Panel != Section.Search) _lastPage = _state.Panel;
        OpenSection(Section.Search);
    }
    private static bool Match(string value, string search) =>
        string.IsNullOrWhiteSpace(search) || search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(k => value.Contains(k, StringComparison.OrdinalIgnoreCase));

    private Control BuildSearch()
    {
        var term = _search.Text?.Trim() ?? "";
        var list = Stack(); list.Spacing = 3;
        if (CurrentMap == null || term == "") return Scroll(list);
        void Add(string title, IEnumerable<Control> hits)
        {
            var rows = hits.Take(8).ToList();
            if (rows.Count == 0) return;
            list.Children.Add(Heading(title));
            foreach (var row in rows) list.Children.Add(row);
        }
        Add("本图地点", MapLabels.For(CurrentMap).Select(p => p.Label).Where(l => Match(l.Text, term))
            .Select(l => ListRow(l.Text, "地名", () => _canvas.FocusWorld(l.World))));
        Add("本图出入口", _canvas.Extracts.Concat(_canvas.Transits).Concat(_canvas.BtrStops).Where(m => Match(m.Name, term))
            .Select(m => ListRow(m.Name, m.Note, () => { if (m.FloorLayer != null) _canvas.SetLayer(m.FloorLayer); _canvas.FocusWorld(new PointF((float)m.X, (float)m.Z)); })));
        Add("钥匙", _canvas.Doors.Where(d => d.KeyName.Length > 0 && Match(MapDoors.DoorLabel(d.KeyName), term))
            .Select(d => ListRow(MapDoors.DoorLabel(d.KeyName), d.Name, () => FocusDoor(d))));
        Add("任务", TarkovData.TaskNames.Where(t => Match(t.Value, term))
            .Select(t => ListRow(t.Value, TaskMetadata.TraderLabel(TarkovData.TaskTrader.GetValueOrDefault(t.Key) ?? ""),
                () => { OpenSection(Section.Tasks); SelectTask(t.Key); })));
        Add("物品", TarkovData.ItemNames.Where(v => Match(v.Value, term))
            .Select(v => ItemRow(v.Key, v.Value, TarkovData.SpawnPoints.GetValueOrDefault(CurrentMap.Data)?.GetValueOrDefault(v.Key))));
        if (list.Children.Count == 0) list.Children.Add(Note("本图地点、钥匙、任务名称与物品中没有匹配结果。"));
        list.Children.Add(Rule()); list.Children.Add(Wide(Btn("在所有任务目标中搜索", () => { OpenSection(Section.Tasks); SearchTasks(term); })));
        return Scroll(list);
    }
}
