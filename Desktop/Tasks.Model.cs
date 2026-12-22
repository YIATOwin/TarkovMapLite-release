using System.Text.Json;

namespace TarkovMapLite;

/// <summary>桌面与手机共用任务查询和元数据，筛选列表不会更改地图的点位集合。</summary>
internal sealed class TaskBrowserModel
{
    public sealed record Option(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private object? _dataSource;
    private TaskEntry[] _catalog = [];
    private string _metadata = "";
    public IReadOnlyDictionary<string, Option[]> Options { get; private set; } = new Dictionary<string, Option[]>();
    public string OptionsJson { get; private set; } = "{}";
    public string FilterJson { get; private set; } = "{}";
    public MobileTask[] Rows { get; private set; } = [];
    public int Total { get; private set; }
    public string Summary { get; private set; } = "";
    public string AdvancedSummary { get; private set; } = "";
    public int UnknownCount { get; private set; }
    public int Version { get; private set; }

    public bool LoadCatalog()
    {
        if (ReferenceEquals(_dataSource, TarkovData.TaskMetadata)) return false;
        _dataSource = TarkovData.TaskMetadata;
        _catalog = TaskQuery.Build();
        var regions = new List<Option> { new("current", "当前地图"), new("all", "全部地区"),
            new("any", "任意地区"), new("unknown", "地区未知") };
        regions.AddRange(MapPack.Maps.GroupBy(m => m.Data).Select(g => g.First())
            .Select(m => new Option(m.Data, TaskQuery.MapLabel(m.Data))));
        regions.AddRange(_catalog.SelectMany(t => t.Metadata.Regions).Distinct()
            .Where(k => !regions.Any(r => r.Value == k)).Select(k => new Option(k, TaskQuery.MapLabel(k))));
        var traders = new[] { new Option("", "全部商人") }.Concat(_catalog.GroupBy(t => t.TraderId)
            .Where(g => g.Key.Length > 0).Select(g => new Option(g.Key, g.First().Metadata.TraderName))).ToArray();
        var states = new[] { new Option("-1", "全部状态"), new("1", "进行中"), new("3", "已完成"),
            new("2", "已失败"), new("0", "日志未记录") };
        var categories = new[] { new Option("", "全部类别") }.Concat(TaskQuery.Categories.Select(c => new Option(c, c))).ToArray();
        var factions = new[] { new Option("", "全部阵营"), new("Any", "通用阵营"), new("USEC", "USEC"), new("BEAR", "BEAR") };
        var kappa = new[] { new Option("", "Kappa 不限"), new("true", "Kappa 必需"), new("false", "Kappa 非必需") };
        var lightkeeper = new[] { new Option("", "灯塔商人 不限"), new("true", "灯塔商人 必需"), new("false", "灯塔商人 非必需") };
        var storySeries = StoryTasks.AllSeries.OrderBy(c => c.Order)
            .Select(c => new Option(c.Id, $"{c.Order}. {c.Name}")).ToArray();
        Options = new Dictionary<string, Option[]>
        {
            ["region"] = regions.ToArray(),
            ["status"] = states,
            ["trader"] = traders,
            ["category"] = categories,
            ["faction"] = factions,
            ["kappa"] = kappa,
            ["lightkeeper"] = lightkeeper,
            ["storySeries"] = storySeries
        };
        OptionsJson = JsonSerializer.Serialize(new { regions, traders, states, categories, factions, kappa, lightkeeper, storySeries }, Json);
        var merchant = _catalog.Where(t => !t.IsStory).ToArray();
        UnknownCount = merchant.Count(t => t.Metadata.MinLevel == null || t.Metadata.Faction == null ||
            t.Metadata.Kappa == null || t.Metadata.Lightkeeper == null || !t.Metadata.RegionKnown);
        var dates = merchant.Select(t => t.Metadata.AsOf).Where(d => d.Length > 0).Distinct().Order().ToArray();
        var metadata = new List<string>();
        if (dates.Length > 0) metadata.Add("元数据快照 " + (dates.Length == 1 ? dates[0] : dates[0] + "～" + dates[^1]));
        if (UnknownCount > 0) metadata.Add($"{UnknownCount} 项任务的部分字段未知，按对应条件筛选时会排除这些任务。");
        _metadata = string.Join('\n', metadata);
        return true;
    }

    private static TaskFilter StoryFilter(TaskFilter filter, bool show) => show
        ? filter with
        {
            ShowStory = true,
            Trader = StoryTasks.TraderId,
            Status = -1,
            Category = "",
            Search = "",
            PlayerLevel = null,
            Faction = "",
            Kappa = null,
            Lightkeeper = null
        }
        : filter with
        {
            ShowStory = false,
            Trader = filter.Trader == StoryTasks.TraderId ? "" : filter.Trader,
            Status = filter.Trader == StoryTasks.TraderId ? 1 : filter.Status
        };

    public TaskFilter Patch(TaskFilter filter, string field, string value)
    {
        if (Options.TryGetValue(field, out var options) && !options.Any(o => o.Value == value)) return filter;
        bool? Flag() => bool.TryParse(value, out var flag) ? flag : null;
        return field switch
        {
            "showStory" when bool.TryParse(value, out var show) => StoryFilter(filter, show),
            "storySeries" when StoryTasks.AllSeries.Any(c => c.Id == value) => StoryFilter(filter, true) with { StorySeries = value },
            "trader" when value == StoryTasks.TraderId => StoryFilter(filter, true),
            "search" => filter with { Search = value },
            "region" => filter with { Region = value },
            "status" when int.TryParse(value, out var state) => filter with { Status = state },
            "trader" when value.Length == 0 || _catalog.Any(t => t.TraderId == value) => filter with { Trader = value },
            "category" => filter with { Category = value },
            "faction" => filter with { Faction = value },
            "playerLevel" when value.Length == 0 => filter with { PlayerLevel = null },
            "playerLevel" when int.TryParse(value, out var n) && n is >= 1 and <= 100 => filter with { PlayerLevel = n },
            "kappa" => filter with { Kappa = Flag() },
            "lightkeeper" => filter with { Lightkeeper = Flag() },
            "reset" => new(),
            _ => filter,
        };
    }

    public TaskEntry? Find(string id) => _catalog.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    public MobileTaskMap[] Destinations(string? id, string? current) => id is not { Length: > 0 } ? [] :
        Find(id)?.Metadata.Regions.Where(key => key != current)
            .Select(key => MapPack.Maps.FirstOrDefault(m => m.Data == key)).Where(m => m != null)
            .Select(m => new MobileTaskMap(m!.Key, m.DisplayName)).ToArray() ?? [];

    // Reuse unchanged rows. Frequent log updates must not reset scrolling or selection.
    public void Query(TaskFilter filter, string current, TaskLog log)
    {
        var rows = new List<MobileTask>();
        var onlyStory = filter.Trader == StoryTasks.TraderId;
        Total = 0;
        foreach (var task in _catalog)
        {
            if (task.IsStory ? filter.ShowStory && task.StorySeries == filter.StorySeries : !onlyStory) Total++;
            var state = task.IsStory ? TaskState.None : log.StateOf(task.Id);
            if (!TaskQuery.Matches(task, filter, current, state)) continue;
            var tags = TaskQuery.Tags(task, state, DoneZones.IsDone(task.Id, current));
            var prior = rows.Count < Rows.Length ? Rows[rows.Count] : null;
            rows.Add(prior != null && prior.Id == task.Id && prior.Name == task.Name && prior.State == state
                && prior.Tags!.SequenceEqual(tags) ? prior : new MobileTask(task.Id, task.Name, "", state, tags));
        }
        if (!Rows.SequenceEqual(rows))
        {
            Rows = rows.ToArray();
            Version++;
        }
        FilterJson = JsonSerializer.Serialize(filter, Json);
        var summary = new List<string>();
        void Selected(string field, string value)
        {
            if (value.Length > 0 && Options[field].FirstOrDefault(o => o.Value == value) is { } option) summary.Add(option.Label);
        }
        if (!onlyStory) Selected("trader", filter.Trader);
        Selected("category", filter.Category);
        Selected("faction", filter.Faction);
        Selected("kappa", filter.Kappa?.ToString().ToLowerInvariant() ?? "");
        Selected("lightkeeper", filter.Lightkeeper?.ToString().ToLowerInvariant() ?? "");
        if (filter.PlayerLevel is { } level) summary.Add($"角色 {level} 级（仅等级条件）");
        AdvancedSummary = string.Join(" · ", summary);
        var lines = new List<string>();
        if (summary.Count > 0) lines.Add(AdvancedSummary);
        if (filter.Search.Length > 0) lines.Add("搜索 “" + filter.Search + "”");
        if (filter.ShowStory && StoryTasks.AllSeries.FirstOrDefault(c => c.Id == filter.StorySeries) is { } series)
        {
            lines.Add($"{series.Name} · {series.Tasks.Length} 个子任务，{series.Tasks.Count(t => t.Zones.Length > 0)} 个有坐标");
            lines.Add("主线仅手动显示，不读取日志进度，每次启动默认关闭。");
        }
        if (!onlyStory && _metadata.Length > 0) lines.Add(_metadata);
        Summary = string.Join('\n', lines);
    }
}
