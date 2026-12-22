using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Option = TarkovMapLite.TaskBrowserModel.Option;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private string _taskStatesJson = "{}";
    private string _storyZoneSignature = "";
    private object? _storyBaseZones;
    private List<ZoneShape>? _combinedTaskZones;
    private MobileTask? _shownTask;
    private object? _shownTaskZones;
    private MobileTaskMap[] _mobileDestinations = [];
    private MobileLink[] _mobileLinks = [];
    private string[] _mobileObjectives = [];
    private MobileItem[] _mobileItems = [];
    private IReadOnlyList<ZoneShape> _mobileTaskZones = [];
    private int _taskContentVersion;

    private void CommitTaskSearch()
    {
        _taskSearchTimer.Stop();
        var text = _taskLevel.Text?.Trim() ?? "";
        if (text.Length > 0 && (!int.TryParse(text, out var number) || number is < 1 or > 100))
        {
            _taskWarning.Text = "角色等级请输入 1–100，留空不限";
            _taskWarning.IsVisible = true;
            return;
        }
        ChangeTaskFilter(_taskFilter with
        {
            Search = _taskSearch.Text ?? "",
            PlayerLevel = int.TryParse(text, out var level) ? level : null
        });
    }

    private void SyncTaskControls(bool catalogChanged)
    {
        _syncingTaskControls = true;
        try
        {
            if (catalogChanged)
            {
                foreach (var (field, box) in _taskCombos) box.ItemsSource = _taskModel.Options[field];
            }
            void Select(string key, string value)
            {
                _taskCombos[key].SelectedItem = _taskModel.Options[key].FirstOrDefault(o => o.Value == value);
            }
            Select("region", _taskFilter.Region);
            Select("status", _taskFilter.Status.ToString());
            Select("trader", _taskFilter.Trader);
            Select("category", _taskFilter.Category);
            Select("faction", _taskFilter.Faction);
            Select("kappa", _taskFilter.Kappa?.ToString().ToLowerInvariant() ?? "");
            Select("lightkeeper", _taskFilter.Lightkeeper?.ToString().ToLowerInvariant() ?? "");
            Select("storySeries", _taskFilter.StorySeries);
            if (_taskSearchTimer.IsEnabled) return;
            if ((_taskSearch.Text ?? "") != _taskFilter.Search) _taskSearch.Text = _taskFilter.Search;
            var level = _taskFilter.PlayerLevel?.ToString() ?? "";
            if ((_taskLevel.Text ?? "") != level) _taskLevel.Text = level;
        }
        finally { _syncingTaskControls = false; }
    }

    private void PatchTaskFilter(string field, string value)
    {
        if (field is "reset" or "search" or "playerLevel" or "storySeries" or "showStory"
            || field == "trader" && value == StoryTasks.TraderId) _taskSearchTimer.Stop();
        ApplyTaskFilter(_taskModel.Patch(_taskFilter, field, value));
    }

    private void ChangeTaskFilter(TaskFilter filter)
    {
        _taskSearchTimer.Stop();
        ApplyTaskFilter(filter);
    }

    private void ApplyTaskFilter(TaskFilter filter)
    {
        var next = filter.Normalize();
        var changedPreference = (_taskFilter with { Search = "" }) != (next with { Search = "" });
        var changed = _taskFilter != next;
        _taskFilter = next;
        _viewSettings.AnyRegion = next.Region == "any";
        _taskWarning.IsVisible = false;
        if (changedPreference) _taskFilter.Save();
        if (_taskModel.Options.Count > 0) SyncTaskControls(false);
        RefreshTaskList();
        if (changed && _taskList.Scroll is { } scroller) scroller.Offset = default;
    }

    private void SearchTasks(string query)
    {
        ChangeTaskFilter(new TaskFilter
        {
            Region = "all",
            Status = -1,
            Search = query,
            ShowStory = _taskFilter.ShowStory,
            StorySeries = _taskFilter.StorySeries
        });
        _taskSearch.Focus();
        _taskSearch.SelectAll();
    }

    private void RefreshTaskList()
    {
        if (_taskCombos.Count == 0) return;
        var data = CurrentMap?.Data ?? "";
        var catalogChanged = _taskModel.LoadCatalog();
        if (catalogChanged)
        {
            if (!_taskModel.Options["region"].Any(o => o.Value == _taskFilter.Region)) _taskFilter = _taskFilter with { Region = "current" };
            if (!_taskModel.Options["trader"].Any(o => o.Value == _taskFilter.Trader)) _taskFilter = _taskFilter with { Trader = "" };
            SyncTaskControls(true);
        }
        UpdateStoryMapZones();
        var version = _taskModel.Version;
        _taskModel.Query(_taskFilter, data, _log);
        var changed = _taskModel.Version != version;
        var selected = _taskModel.Rows.FirstOrDefault(r => r.Id == _currentTaskId);
        if (changed || catalogChanged || _taskList.ItemsSource == null)
        {
            _taskContentVersion++;
            _refreshingTasks = true;
            try
            {
                // Keep offset and selection on log changes. A new filter deliberately starts at the top.
                var previous = _taskList.Scroll?.Offset ?? default;
                _taskList.ItemsSource = _taskModel.Rows;
                _taskList.SelectedItem = selected;
                if (_taskList.Scroll != null) _taskList.Scroll.Offset = previous;
            }
            finally { _refreshingTasks = false; }
        }
        _taskEmptyViewport.IsVisible = _taskModel.Rows.Length == 0;
        _taskList.IsVisible = !_taskEmptyViewport.IsVisible;
        UpdateTaskSummary();
        SetTaskSelection(selected, focus: false, rebuild: catalogChanged);
        _mobileTaskZones = _canvas.HiddenTasks.Count == 0 ? _canvas.ProjectedZones :
            _canvas.ProjectedZones.Where(z => !_canvas.HiddenTasks.Contains(z.TaskId)).ToArray();
        _taskStatesJson = JsonSerializer.Serialize(_mobileTaskZones.Select(z => z.TaskId).Distinct()
            .ToDictionary(id => id, id => StoryTasks.IsTask(id) ? 0 : (int)_log.StateOf(id)));
    }

    private void UpdateStoryMapZones()
    {
        _canvas.ShowStory = _taskFilter.ShowStory;
        var basis = TarkovData.ZonesByMap.GetValueOrDefault(CurrentMap?.Data ?? "");
        var signature = CurrentMap?.Key + "|" + _taskFilter.ShowStory + "|" + _taskFilter.StorySeries;
        if (signature == _storyZoneSignature && ReferenceEquals(basis, _storyBaseZones) &&
            ReferenceEquals(_canvas.Zones, _combinedTaskZones)) return;
        _combinedTaskZones = (basis ?? []).Concat(_taskFilter.ShowStory
            ? StoryTasks.Zones(_taskFilter.StorySeries, CurrentMap?.Data ?? "") : []).ToList();
        _storyZoneSignature = signature;
        _storyBaseZones = basis;
        _canvas.Zones = _combinedTaskZones;
        _canvas.InvalidateVisual();
    }

    private void SelectTask(string? id)
    {
        if (string.IsNullOrEmpty(id)) { CloseTaskDetails(); return; }
        if (_taskModel.Find(id) is not { } entry) return;
        if (!_taskModel.Rows.Any(r => r.Id == entry.Id))
        {
            // A visible map task can be excluded by the list filters. Opening it is an explicit action.
            if (entry.IsStory && !_taskFilter.ShowStory) return;
            ChangeTaskFilter(new TaskFilter
            {
                Region = "all",
                Status = -1,
                ShowStory = _taskFilter.ShowStory,
                StorySeries = entry.IsStory ? entry.StorySeries : _taskFilter.StorySeries
            });
        }
        SelectVisibleTask(entry.Id);
    }

    private void SelectVisibleTask(string id)
    {
        var row = _taskModel.Rows.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        if (row == null) return;
        if (ReferenceEquals(_taskList.SelectedItem, row)) SetTaskSelection(row, focus: true);
        else _taskList.SelectedItem = row;
        if (_taskList.IsEffectivelyVisible) _taskList.ScrollIntoView(row);
    }

    private void CloseTaskDetails()
    {
        if (_taskList.SelectedItem != null) _taskList.SelectedItem = null;
        else SetTaskSelection(null, focus: false);
    }

    private void SetTaskSelection(MobileTask? row, bool focus, bool rebuild = false)
    {
        var id = row?.Id ?? "";
        var changed = id != _currentTaskId;
        _currentTaskId = id;
        var hidden = id.Length > 0 && _canvas.HiddenTasks.Contains(id);
        var show = row != null && !hidden && _canvas.ProjectedZones.Any(z => z.TaskId == id);
        _canvas.SelectedTaskId = show ? id : null;
        if (show && focus && _canvas.ProjectedZones.FirstOrDefault(z => z.FloorKnown && z.TaskId == id) is { } zone)
            _canvas.ShowFloor(zone.Floor);
        if (changed || rebuild || !ReferenceEquals(_shownTask, row) || !ReferenceEquals(_shownTaskZones, _canvas.ProjectedZones))
        {
            _shownTask = row;
            _shownTaskZones = _canvas.ProjectedZones;
            _mobileDestinations = TaskDestinations(id);
            _taskContentVersion++;
            UpdateSpawnPoints(hidden ? "" : id);
            RenderTaskDetail(row, resetScroll: changed);
        }
        _canvas.InvalidateVisual();
    }

    private void UpdateSpawnPoints(string id)
    {
        var map = CurrentMap;
        var layers = new Dictionary<PointF, string?>();
        if (map != null && TarkovData.TaskObjectives.TryGetValue(id, out var objectives)
            && TarkovData.SpawnPoints.TryGetValue(map.Data, out var perItem))
        {
            var ids = objectives.SelectMany(o => o.Items.Concat(o.Keys.SelectMany(k => k))).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var itemId in ids)
            {
                if (!perItem.TryGetValue(itemId, out var list)) continue;
                foreach (var world in list)
                {
                    var (u, v) = MapPack.ToImage(map, world.X, world.Y);
                    layers[new PointF((float)u, (float)v)] = PointHeights.LayerAt(map, "loose", world.X, world.Y);
                }
            }
        }
        _canvas.SpawnPoints = layers.Keys.ToList();
        _canvas.SpawnPointLayers = layers;
    }

    private MobileTaskMap[] TaskDestinations(string? id) => _taskModel.Destinations(id, CurrentMap?.Data);

    private void JumpToTaskMap(string key, string taskId)
    {
        if (!TaskDestinations(taskId).Any(m => m.Key == key)) return;
        SelectMap(key);
        SelectTask(taskId);
    }

    private void ToggleTaskDoneOnMap(MobileTask row)
    {
        if (CurrentMap is not { } map || !_canvas.Zones.Any(z => z.TaskId == row.Id))
        {
            ShowToast("本图没有该任务的点位，请先选择目的地");
            return;
        }
        var hidden = DoneZones.Toggle(row.Id, map.Data);
        _canvas.HiddenTasks = DoneZones.TasksForMap(map.Data);
        RefreshTaskList();
        ShowToast(hidden ? $"已在{map.DisplayName}隐藏该任务点位" : "已恢复本图点位");
    }

    private void WriteTaskState(MobileState state)
    {
        state.Zones = _mobileTaskZones;
        state.SelectedTaskId = _currentTaskId.Length > 0 ? _currentTaskId : null;
        state.OnlyActive = _canvas.OnlyActive;
        state.Tasks = _taskModel.Rows;
        state.TaskFiltersJson = _taskModel.FilterJson;
        state.TaskOptionsJson = _taskModel.OptionsJson;
        state.TaskStatesJson = _taskStatesJson;
        state.TaskSummary = _taskModel.Summary;
        state.TaskContentVersion = _taskContentVersion;
        state.TaskDestinations = _mobileDestinations;
        state.Objectives = _mobileObjectives;
        state.Items = _mobileItems;
        state.WikiLinks = _mobileLinks;
    }

    private bool HandleTaskAction(MobileAction action)
    {
        switch (action.Type)
        {
            case MobileAction.SelectTask:
                if (action.Value.Length > 0) SelectVisibleTask(action.Value);
                else CloseTaskDetails();
                return true;
            case "setTaskFilter":
                try
                {
                    var patch = JsonNode.Parse(action.Value);
                    var field = patch?["field"]?.GetValue<string>();
                    var value = patch?["value"]?.GetValue<string>();
                    if (field != null && value != null) PatchTaskFilter(field, value);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
                return true;
            case "jumpTaskMap":
                JumpToTaskMap(action.Value, _currentTaskId);
                return true;
            default:
                return false;
        }
    }

    private void DisposeTasks()
    {
        _taskSearchTimer.Stop();
        _taskDrawerHide.Stop();
        if (Content is Control workspace) workspace.SizeChanged -= OnTaskWindowResize;
        ClearTaskThumbnails();
    }
}
