using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;

namespace TarkovMapLite;

internal sealed partial class TaskEditorWindow
{
    private static int Selected(int preferred, int count) => count == 0 ? -1 : Math.Clamp(preferred, 0, count - 1);

    private void DetailSelected(ListBox list, bool objective)
    {
        if (_loading || _task == null || list.SelectedIndex < 0) return;
        var requested = list.SelectedIndex;
        try
        {
            Flush();
            if (objective) ListObjectives(requested);
            else ListZones(requested);
        }
        catch (Exception ex)
        {
            Populate(() => list.SelectedIndex = objective ? _objectiveIndex : _zoneIndex);
            SetStatus(ex.Message, true);
        }
    }

    private void ListObjectives(int selected)
    {
        Populate(() =>
        {
            var rows = _task == null ? [] : Objectives.OfType<JsonObject>().Select((o, i) =>
                new DetailRow((i + 1).ToString("D2"), o["d"]?.ToString() ?? "", TaskQuery.CategoryOf(o["t"]?.ToString() ?? ""))).ToArray();
            _objectives.ItemsSource = rows;
            _objectiveIndex = _objectives.SelectedIndex = Selected(selected, rows.Length);
            if (_objectiveIndex >= 0) _objectives.ScrollIntoView(_objectiveIndex);
            var o = SelectedObjective;
            _objectiveFields.IsVisible = o != null;
            _oid.Text = o?["id"]?.ToString() ?? "";
            _description.Text = o?["d"]?.ToString() ?? "";
            _type.Text = o?["t"]?.ToString() ?? "";
            _quantity.Text = o?["c"]?.ToString() ?? "";
            _items.Text = Join(o?["i"]);
            _keys.Text = o?["k"]?.ToJsonString() ?? "[]";
            UpdateTarget();
        });
    }

    private void UpdateTarget()
    {
        _activeObjective.Text = SelectedObjective == null ? "未选择目标" : $"加点目标  {_objectiveIndex + 1} · {Value(_description)}";
        ToolTip.SetTip(_activeObjective, _activeObjective.Text);
    }

    private void FlushObjective()
    {
        if (SelectedObjective is not { } original ||
            !_changed.Overlaps([_oid, _description, _type, _quantity, _items, _keys])) return;
        var obj = original.DeepClone().AsObject();
        var before = obj["id"]?.ToString() ?? "";
        var id = Value(_oid);
        if (id.Length > 0 && Objectives.OfType<JsonObject>().Any(o => o != original && o["id"]?.ToString() == id))
            throw new InvalidDataException("这个目标 ID 已被使用，请换一个。");
        if (Value(_description).Length == 0) throw new InvalidDataException("目标描述不能为空。");
        obj["id"] = id;
        obj["d"] = Value(_description);
        obj["t"] = Value(_type);
        obj["c"] = Value(_quantity).Length == 0 ? null : JsonValue.Create(Integer(_quantity, "目标数量"));
        if (_changed.Contains(_items)) obj["i"] = Codes(_items);
        if (_changed.Contains(_keys))
        {
            const string error = "钥匙组需要使用二维 ID 数组，例如 [[\"钥匙 ID\"]]。";
            JsonNode? keys;
            try { keys = Value(_keys).Length == 0 ? new JsonArray() : JsonNode.Parse(Value(_keys)); }
            catch (JsonException) { throw new InvalidDataException(error); }
            if (keys is not JsonArray rows || rows.Any(row => row is not JsonArray entries ||
                entries.Any(k => k is not JsonValue key || !key.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))))
                throw new InvalidDataException(error);
            obj["k"] = keys;
        }
        // 已有关联的点位跟随目标重命名。空 ID 的旧数据无法确定关联关系，保留原样。
        if (before != "" && (before != id || _changed.Contains(_type)))
        {
            foreach (var zone in Zones.OfType<JsonObject>().Where(z => z["o"]?.ToString() == before))
            {
                zone["o"] = id;
                if (_changed.Contains(_type)) zone["t"] = Value(_type);
                _geometryDirty = true;
            }
        }
        Objectives[_objectiveIndex] = obj;
        _objectivesDirty = true;
        UpdateTarget();
    }

    private void AddObjective()
    {
        if (_task == null) return;
        Flush();
        Objectives.Add(new JsonObject
        {
            ["id"] = "manual-" + Guid.NewGuid().ToString("N"),
            ["d"] = "新目标",
            ["t"] = "visit",
            ["c"] = 1,
            ["i"] = new JsonArray(),
            ["k"] = new JsonArray()
        });
        _objectivesDirty = true;
        Flush();
        ListObjectives(Objectives.Count - 1);
        _description.Focus();
        _description.SelectAll();
    }

    private void DeleteObjective()
    {
        if (SelectedObjective == null) return;
        Flush();
        var id = SelectedObjective["id"]?.ToString();
        if (!string.IsNullOrEmpty(id))
        {
            foreach (var z in Zones.OfType<JsonObject>().Where(z => z["o"]?.ToString() == id))
            {
                z["o"] = "";
                _geometryDirty = true;
            }
        }
        Objectives.RemoveAt(_objectiveIndex);
        _objectivesDirty = true;
        Flush();
        ListObjectives(_objectiveIndex);
        ListZones(_zoneIndex, false);
    }

    private static string FloorName(JsonObject zone) => zone["floorKnown"]?.GetValue<bool>() == false
        ? "楼层未知" : MapPack.Find(zone["m"]?.ToString())?.DeckLabel(zone["f"]?.GetValue<int>() ?? 0)
        ?? (zone["f"]?.GetValue<int>() ?? 0) switch
        {
            0 => "地面",
            var f when f < 0 => $"地下 {-f} 层",
            var f => $"{f + 1} 层"
        };

    private void ListZones(int selected, bool navigate = true)
    {
        Populate(() =>
        {
            var rows = _task == null ? [] : Zones.OfType<JsonObject>().Select((z, i) => new DetailRow(
                (i + 1).ToString("D2"), TaskQuery.MapLabel(z["m"]!.ToString()),
                FloorName(z) + (z["point"]?.GetValue<bool>() == true ? "  ·  单点" : "  ·  区域"))).ToArray();
            _zones.ItemsSource = rows;
            _zoneIndex = _zones.SelectedIndex = Selected(selected, rows.Length);
            if (_zoneIndex >= 0) _zones.ScrollIntoView(_zoneIndex);
            _canvas.EditorSelectedIndex = _zoneIndex;
            var zone = SelectedZone;
            _zoneFields.IsVisible = zone != null;
            _zoneMap.Text = zone?["m"]?.ToString() ?? "";
            _zoneFloor.Text = zone?["f"]?.ToString() ?? "0";
            _zoneId.Text = zone?["o"]?.ToString() ?? "";
            _zoneType.Text = zone?["t"]?.ToString() ?? "visit";
            _known.IsChecked = zone?["floorKnown"]?.GetValue<bool>() ?? true;
            LoadVertices();
            if (navigate && zone != null && MapPack.Find(_zoneMap.Text) is { } map)
            {
                if (_canvas.Map?.Data != map.Data) _map.SelectedItem = map;
                var level = zone["f"]?.GetValue<int>() ?? 0;
                _floor.SelectedItem = _floor.Items.OfType<Floor>().FirstOrDefault(f => f.Number == level)
                    ?? _floor.Items.OfType<Floor>().FirstOrDefault();
            }
            Redraw();
        });
    }

    private void LoadVertices()
    {
        var pairs = SelectedZone?["p"]?.AsArray();
        var count = pairs?.Count ?? 0;
        // 拖动时复用输入控件。只在顶点数量改变时重建行。
        if (_vertexInputs.Count != count)
        {
            _vertices.Children.Clear();
            _vertexInputs.Clear();
            for (var i = 0; i < count; i++)
            {
                var index = i;
                var x = Input();
                var z = Input();
                Watch(x); Watch(z);
                _vertexInputs.Add((x, z));
                var remove = Command("删除", () => DeleteVertex(index), "ghost");
                remove.IsEnabled = count > 3;
                _vertices.Children.Add(Columns("26,*,*,62", Caption((i + 1).ToString("D2")), x, z, remove));
            }
        }
        Populate(() =>
        {
            for (var i = 0; i < count; i++)
            {
                var pair = pairs![i]!.AsArray();
                _vertexInputs[i].X.Text = pair[0]!.GetValue<double>().ToString("0.#####", CultureInfo.InvariantCulture);
                _vertexInputs[i].Z.Text = pair[1]!.GetValue<double>().ToString("0.#####", CultureInfo.InvariantCulture);
            }
        });
    }

    private static double Coordinate(TextBox box)
    {
        if (double.TryParse(Value(box), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite((float)value))
            return value;
        throw new InvalidDataException("顶点坐标必须是有限数字，小数请使用英文句点。");
    }

    private void FlushZone()
    {
        if (SelectedZone is not { } zone) return;
        var moved = _vertexInputs.Any(v => _changed.Contains(v.X) || _changed.Contains(v.Z));
        if (!moved && !_changed.Overlaps([_zoneMap, _zoneFloor, _zoneId, _zoneType, _known])) return;
        var map = MapPack.Find(Value(_zoneMap)) ?? throw new InvalidDataException("地图标识无效，请填写地图 key，例如 lighthouse。");
        var floor = Integer(_zoneFloor, "楼层编号", true);
        if (moved)
        {
            // 保留未修改坐标的原始精度，显示时才做舍入。
            var original = zone["p"]!.AsArray();
            double Read(TextBox input, int row, int axis) => _changed.Contains(input)
                ? Coordinate(input) : original[row]![axis]!.GetValue<double>();
            zone["p"] = new JsonArray(_vertexInputs.Select((v, i) =>
                (JsonNode)new JsonArray(Read(v.X, i, 0), Read(v.Z, i, 1))).ToArray());
            zone["point"] = false;
        }
        if (moved || _changed.Contains(_zoneMap) || _changed.Contains(_zoneFloor) || _changed.Contains(_known))
            zone.Remove("y");
        zone["m"] = map.Data;
        zone["f"] = floor;
        zone["o"] = Value(_zoneId);
        zone["t"] = Value(_zoneType);
        zone["floorKnown"] = _known.IsChecked == true;
        _geometryDirty = true;
        Redraw();
    }

    private void ChangeMap()
    {
        if (_map.SelectedItem is not MapProjection map) return;
        _canvas.SetMap(map, map.DisplayName);
        _floor.ItemsSource = new[] { new Floor("", map.BaseLabel, 0) }
            .Concat(map.Layers.Select(l => new Floor(l.SvgLayer, l.Name, l.Floor))).ToArray();
        _floor.SelectedIndex = 0;
        Redraw();
    }

    private void Redraw()
    {
        _canvas.EditorZones = _task == null ? [] : Zones.OfType<JsonObject>().Select(z =>
            new MapCanvas.EditorArea(z["m"]!.ToString(), z["f"]?.GetValue<int>() ?? 0,
                z["p"]!.AsArray().OfType<JsonArray>().Select(p => new PointF((float)p[0]!.GetValue<double>(), (float)p[1]!.GetValue<double>())).ToArray())).ToList();
        _canvas.InvalidateVisual();
    }

    private void AddPoint(PointF point)
    {
        if (_place.IsChecked != true || _task == null || _map.SelectedItem is not MapProjection map || _tab == 3) return;
        Flush();
        var obj = SelectedObjective;
        var x = (double)point.X;
        var z = (double)point.Y;
        Zones.Add(new JsonObject
        {
            ["m"] = map.Data,
            ["f"] = (_floor.SelectedItem as Floor)?.Number ?? 0,
            ["floorKnown"] = true,
            ["o"] = obj?["id"]?.ToString() ?? "",
            ["t"] = obj?["t"]?.ToString() ?? "visit",
            ["point"] = true,
            ["p"] = new JsonArray(new JsonArray(x - 4, z - 4), new JsonArray(x + 4, z - 4),
                new JsonArray(x + 4, z + 4), new JsonArray(x - 4, z + 4))
        });
        GeometryChanged(Zones.Count - 1);
        SetStatus($"已添加点位 {Zones.Count}，世界坐标 X {x:0.##} · Z {z:0.##}");
    }

    private void MovePoint(int index, PointF point)
    {
        if (_task == null || _tab == 3 || index < 0 || index >= Zones.Count) return;
        if (_changed.Count > 0) Flush();
        var zone = Zones[index]!.AsObject();
        var points = zone["p"]!.AsArray().OfType<JsonArray>().ToArray();
        var dx = point.X - points.Average(p => p[0]!.GetValue<double>());
        var dz = point.Y - points.Average(p => p[1]!.GetValue<double>());
        foreach (var p in points)
        {
            p[0] = p[0]!.GetValue<double>() + dx;
            p[1] = p[1]!.GetValue<double>() + dz;
        }
        zone.Remove("y");
        _dirty = _geometryDirty = true;
        if (_zoneIndex != index) ListZones(index, false);
        else
        {
            if (_tab == 2) LoadVertices();
            Redraw();
        }
        UpdateIndicators();
        SetStatus($"已移动点位 {index + 1} · 世界坐标 X {point.X:0.##} · Z {point.Y:0.##}");
    }

    private void DeleteZone()
    {
        if (SelectedZone == null) return;
        Flush();
        Zones.RemoveAt(_zoneIndex);
        GeometryChanged(_zoneIndex);
    }

    private void AddVertex()
    {
        if (SelectedZone == null) return;
        Flush();
        var p = SelectedZone["p"]!.AsArray();
        // 在末尾和首点间插入中点，保持形状且不产生重复顶点。
        double Mid(int index) => (p[0]![index]!.GetValue<double>() + p[^1]![index]!.GetValue<double>()) / 2;
        p.Add(new JsonArray(Mid(0), Mid(1)));
        SelectedZone["point"] = false;
        SelectedZone.Remove("y");
        GeometryChanged(_zoneIndex);
        _vertexInputs[^1].X.Focus();
    }

    private void DeleteVertex(int index)
    {
        if (SelectedZone == null) return;
        Flush();
        var p = SelectedZone["p"]!.AsArray();
        if (p.Count <= 3) throw new InvalidDataException("区域至少需要三个顶点。");
        p.RemoveAt(index);
        SelectedZone["point"] = false;
        SelectedZone.Remove("y");
        GeometryChanged(_zoneIndex);
    }

    private void GeometryChanged(int index)
    {
        _geometryDirty = true;
        Flush();
        ListZones(index, false);
    }
}
