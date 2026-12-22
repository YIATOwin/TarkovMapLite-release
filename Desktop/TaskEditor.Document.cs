using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace TarkovMapLite;

internal sealed partial class TaskEditorWindow
{
    private readonly JsonArray _base = TarkovData.BaseTasks();
    private JsonObject _document = TaskOverrides.Read();
    private Dictionary<string, JsonObject> _catalog = new(StringComparer.OrdinalIgnoreCase);
    private JsonObject? _task;
    private string _path = TaskOverrides.FilePath;
    private readonly HashSet<Control> _changed = [];
    private bool _loading, _dirty, _geometryDirty, _objectivesDirty, _jsonChanged;
    private int _tab, _objectiveIndex = -1, _zoneIndex = -1;

    private sealed record Row(string Id, string Name, bool Edited)
    {
        public override string ToString() => Name;
    }
    private sealed record DetailRow(string Number, string Title, string Meta);
    private sealed record Floor(string Layer, string Name, int Number)
    {
        public override string ToString() => Name;
    }

    private string? TaskId => _task?["id"]?.ToString();
    private JsonArray Patches => _document["tasks"]!.AsArray();
    private JsonArray Objectives => _task!["obj"]!.AsArray();
    private JsonArray Zones => _task!["zones"]!.AsArray();
    private JsonObject? SelectedObjective => _task != null && _objectiveIndex >= 0 && _objectiveIndex < Objectives.Count
        ? Objectives[_objectiveIndex]!.AsObject() : null;
    private JsonObject? SelectedZone => _task != null && _zoneIndex >= 0 && _zoneIndex < Zones.Count
        ? Zones[_zoneIndex]!.AsObject() : null;

    private static bool Matches(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private JsonObject? Patch(string? id) => Patches.OfType<JsonObject>().FirstOrDefault(p => Matches(p["id"]?.ToString(), id));

    private void Populate(Action action)
    {
        var previous = _loading;
        _loading = true;
        try { action(); }
        finally { _loading = previous; }
    }

    private void WireEvents()
    {
        foreach (var field in new[] { _name, _trader, _regions, _level, _source, _oid, _description, _type, _quantity, _items, _keys, _zoneMap, _zoneFloor, _zoneId, _zoneType })
            Watch(field);
        foreach (var c in new[] { _faction, _kappa, _lightkeeper })
            c.SelectionChanged += (_, _) => Touch(c);
        _known.IsCheckedChanged += (_, _) => Touch(_known);
        _search.PropertyChanged += (_, e) =>
        {
            if (_loading || e.Property != TextBox.TextProperty) return;
            _searchDelay.Stop();
            _searchDelay.Start();
        };
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            Guard(() => { Flush(); FilterTasks(TaskId); });
        };
        _json.PropertyChanged += (_, e) =>
        {
            if (!_loading && e.Property == TextBox.TextProperty)
            {
                _jsonChanged = true;
                UpdateIndicators();
            }
        };
        _tasks.SelectionChanged += (_, _) =>
        {
            if (_loading || _tasks.SelectedItem is not Row row) return;
            try { Flush(); LoadTask(row.Id); }
            catch (Exception ex)
            {
                Populate(() => _tasks.SelectedItem = _tasks.Items.OfType<Row>().FirstOrDefault(t => Matches(t.Id, TaskId)));
                SetStatus(ex.Message, true);
            }
        };
        _objectives.SelectionChanged += (_, _) => DetailSelected(_objectives, true);
        _zones.SelectionChanged += (_, _) => DetailSelected(_zones, false);
        _map.SelectionChanged += (_, _) => Guard(ChangeMap);
        _floor.SelectionChanged += (_, _) =>
        {
            if (_floor.SelectedItem is Floor floor) _canvas.SetLayer(floor.Layer);
        };
        _canvas.FloorRequested += layer =>
        {
            var item = _floor.Items.OfType<Floor>().FirstOrDefault(f => f.Layer == layer);
            if (item != null) _floor.SelectedItem = item;
        };
        _canvas.EditorAdd += p => Guard(() => AddPoint(p));
        _canvas.EditorMoved += (i, p) => Guard(() => MovePoint(i, p));
    }

    private void Watch(TextBox box)
    {
        // TextChanged is dispatched after layout. Observe the synchronous property change so
        // populating fields, navigating quickly and Ctrl+S cannot commit a stale or untouched row.
        box.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) Touch(box);
        };
    }

    private void Touch(Control field)
    {
        if (_loading || _task == null) return;
        _changed.Add(field);
        _dirty = true;
        UpdateIndicators();
    }

    private void UpdateIndicators()
    {
        _indicator.Text = _jsonChanged ? "JSON 待校验" : _dirty ? "未保存" : $"本地修订 {Patches.Count}";
        _file.Text = _path;
        ToolTip.SetTip(_file, _path);
        _reset.IsEnabled = _task != null && _tab != 3 && (_changed.Count > 0 || _geometryDirty || Patch(TaskId) != null);
        _place.IsEnabled = _task != null && _tab != 3;
        _canvas.EditorEnabled = _tab != 3;
        _create.IsEnabled = _sidebar.IsEnabled = _tab != 3;
    }

    private void ReloadCatalog(string? id = null)
    {
        _searchDelay.Stop();
        _catalog = TaskOverrides.Apply(_base, _document).OfType<JsonObject>()
            .ToDictionary(t => t["id"]!.ToString(), StringComparer.OrdinalIgnoreCase);
        FilterTasks(id);
    }

    private void FilterTasks(string? preferred)
    {
        var query = _search.Text?.Trim() ?? "";
        var edited = Patches.Select(p => p!["id"]!.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = _catalog.Select(p => new Row(p.Key, p.Value["name"]?.ToString() ?? p.Key, edited.Contains(p.Key)))
            .Where(r => r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || r.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Edited).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var selected = rows.FirstOrDefault(r => Matches(r.Id, preferred)) ?? rows.FirstOrDefault();
        Populate(() =>
        {
            _tasks.ItemsSource = rows;
            _tasks.SelectedItem = selected;
            _count.Text = rows.Length > 0 ? $"任务  {rows.Length}" : "无匹配任务";
        });
        if (selected != null) _tasks.ScrollIntoView(selected);
        LoadTask(selected?.Id);
    }

    private void LoadTask(string? id)
    {
        _changed.Clear();
        _geometryDirty = _objectivesDirty = false;
        _task = id == null ? null : _catalog[id].DeepClone().AsObject();
        Populate(() =>
        {
            if (_task != null)
            {
                _task["obj"] ??= new JsonArray();
                _task["zones"] = new JsonArray(TaskLocations.Merge(_task).Cast<JsonNode>().ToArray());
            }
            var meta = _task?["meta"] as JsonObject;
            _taskName.Text = _name.Text = _task?["name"]?.ToString() ?? id ?? "";
            if (_task == null) _taskName.Text = "未选择任务";
            _taskId.Text = id ?? "";
            ToolTip.SetTip(_taskId, id);
            _trader.Text = _task?["trader"]?.ToString() ?? "";
            _source.Text = _task?["source"]?.ToString() ?? "";
            _level.Text = meta?["MinLevel"]?.ToString() ?? "";
            _regions.Text = Join(meta?["Regions"]);
            _faction.SelectedIndex = TaskMetadata.NormalizeFaction(meta?["Faction"]?.ToString()) switch
            { "Any" => 1, "USEC" => 2, "BEAR" => 3, _ => 0 };
            _kappa.SelectedIndex = Flag(meta?["Kappa"]);
            _lightkeeper.SelectedIndex = Flag(meta?["Lightkeeper"]);
            ListObjectives(0);
            ListZones(0);
            for (var i = 0; i < 3; i++) _pages[i].IsEnabled = _task != null;
        });
        if (_task != null && Zones.Count == 0 && _task["meta"]?["Regions"] is JsonArray regions)
        {
            var firstMap = regions.Select(r => MapPack.Find(r?.ToString())).FirstOrDefault(m => m != null);
            if (firstMap != null) _map.SelectedItem = firstMap;
        }
        ShowPage(_tab);
        SetStatus(id == null ? "请更换搜索词，或新增任务。" : "本地修订优先于联网数据，保存后在主窗口生效。");
    }

    private void SwitchTab(int page)
    {
        if (_tab == page) return;
        Flush();
        if (_tab == 1) ListObjectives(_objectiveIndex);
        if (_tab == 2 || page == 2) ListZones(_zoneIndex, false);
        if (page == 3)
        {
            _searchDelay.Stop();
            LoadJson();
        }
        ShowPage(page);
    }

    private void ShowPage(int page)
    {
        _tab = page;
        for (var i = 0; i < _pages.Length; i++)
        {
            _pages[i].IsVisible = i == page;
            _tabs[i].Foreground = i == page ? Accent : Muted;
            _tabs[i].Background = i == page ? Edge : Avalonia.Media.Brushes.Transparent;
        }
        UpdateIndicators();
    }

    private void LoadJson()
    {
        Populate(() => _json.Text = _document.ToJsonString(TaskOverrides.Pretty));
        _jsonChanged = false;
        UpdateIndicators();
    }

    private void ApplyJson()
    {
        var validated = TaskOverrides.Parse(_json.Text ?? "");
        ReplaceDocument(validated, true);
        SetStatus("修订 JSON 已校验并应用到草稿，保存后生效。");
    }

    private void ReplaceDocument(JsonObject document, bool dirty)
    {
        var id = TaskId;
        _document = document;
        _dirty = dirty;
        _jsonChanged = false;
        _tab = 0;
        Populate(() => _search.Text = "");
        ReloadCatalog(id);
    }

    private static int Flag(JsonNode? value) => value == null ? 0 : value.GetValue<bool>() ? 1 : 2;
    private static JsonNode? FlagValue(ComboBox choice) => choice.SelectedIndex <= 0 ? null : JsonValue.Create(choice.SelectedIndex == 1);
    private static string Value(TextBox input) => input.Text?.Trim() ?? "";
    private static string Join(JsonNode? array) => array is JsonArray list ? string.Join(", ", list.Select(i => i?.ToString())) : "";
    private static JsonArray Codes(TextBox input) => new(Value(input).Split([',', '，', '\r', '\n'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());

    private static int Integer(TextBox input, string field, bool signed = false)
    {
        if (int.TryParse(Value(input), out var result) && (signed || result >= 0)) return result;
        throw new InvalidDataException(field + (signed ? "请填写整数。" : "请填写非负整数。"));
    }

    /// <summary>只写实际编辑的字段，避免改一个名称就把联网目标或坐标一起固定。</summary>
    private void Flush()
    {
        if (_jsonChanged) throw new InvalidDataException("请先校验并应用 JSON，或撤回文本修改。");
        if (_loading || _task == null || (_changed.Count == 0 && !_geometryDirty && !_objectivesDirty)) return;
        var id = TaskId!;
        var old = Patch(id);
        var patch = old?.DeepClone().AsObject() ?? new JsonObject { ["id"] = id };
        if (_changed.Contains(_name))
        {
            if (Value(_name).Length == 0) throw new InvalidDataException("任务名称不能为空。");
            patch["name"] = Value(_name);
        }
        if (_changed.Contains(_trader)) patch["trader"] = Value(_trader);
        if (_changed.Contains(_source)) patch["source"] = Value(_source);
        var meta = patch["meta"] as JsonObject ?? new JsonObject();
        if (_changed.Contains(_regions))
        {
            meta["Regions"] = Codes(_regions);
            meta["RegionKnown"] = meta["Regions"]!.AsArray().Count != 0;
        }
        if (_changed.Contains(_level)) meta["MinLevel"] = Value(_level).Length == 0 ? null : JsonValue.Create(Integer(_level, "最低等级"));
        if (_changed.Contains(_faction)) meta["Faction"] = TaskMetadata.NormalizeFaction(_faction.SelectedItem?.ToString());
        if (_changed.Contains(_kappa)) meta["Kappa"] = FlagValue(_kappa);
        if (_changed.Contains(_lightkeeper)) meta["Lightkeeper"] = FlagValue(_lightkeeper);
        if (meta.Count > 0 && meta.Parent == null) patch["meta"] = meta;

        FlushObjective();
        FlushZone();
        if (_objectivesDirty) patch["obj"] = Objectives.DeepClone();
        if (_geometryDirty) patch["zones"] = Zones.DeepClone();
        patch["updatedAt"] = DateTimeOffset.Now.ToString("o");
        if (old != null) Patches[Patches.IndexOf(old)] = patch;
        else Patches.Add(patch);
        // 没有任何修订时 Apply 直接返回上游数组。仅复制正在编辑的条目，避免撤销后仍显示草稿。
        var merged = _catalog[id].DeepClone().AsObject();
        _catalog[id] = merged;
        foreach (var (field, value) in patch)
        {
            if (field == "meta" && value is JsonObject changes)
            {
                var target = (merged["meta"] ??= new JsonObject()).AsObject();
                foreach (var (key, item) in changes) target[key] = item?.DeepClone();
            }
            else merged[field] = value?.DeepClone();
        }
        if (_geometryDirty) merged["manualLocations"] = true;
        _taskName.Text = merged["name"]?.ToString() ?? id;
        if (_tasks.ItemsSource is Row[] list &&
            Array.FindIndex(list, row => Matches(row.Id, id)) is var at && at >= 0 &&
            (!list[at].Edited || list[at].Name != _taskName.Text))
        {
            var next = list.ToArray();
            next[at] = new Row(id, _taskName.Text, true);
            var selection = _tasks.SelectedIndex;
            Populate(() => { _tasks.ItemsSource = next; _tasks.SelectedIndex = selection; });
        }
        _changed.Clear();
        _geometryDirty = _objectivesDirty = false;
        _dirty = true;
        UpdateIndicators();
    }

    private void NewTask()
    {
        Flush();
        var id = "manual-" + Guid.NewGuid().ToString("N");
        Patches.Add(new JsonObject
        {
            ["id"] = id,
            ["name"] = "新任务",
            ["trader"] = "",
            ["obj"] = new JsonArray(),
            ["zones"] = new JsonArray()
        });
        _dirty = true;
        _tab = 0;
        Populate(() => _search.Text = "");
        ReloadCatalog(id);
        _name.Focus();
        _name.SelectAll();
        SetStatus("草稿使用临时 ID。可在“修订 JSON”中改为游戏真实任务 ID，以匹配日志。");
    }

    private void ResetTask()
    {
        if (_task == null) return;
        var id = TaskId;
        if (Patch(id) is { } old) Patches.Remove(old);
        _dirty = true;
        ReloadCatalog(id);
        SetStatus("已撤销此任务的本地修订。保存后主窗口生效。");
    }
}
