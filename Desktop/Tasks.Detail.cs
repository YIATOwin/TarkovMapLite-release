using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private readonly Grid _taskDrawer = new() { IsVisible = false, ClipToBounds = true, ZIndex = 1 };
    private readonly StackPanel _taskDetailContent = new() { Spacing = 10, Margin = new(16, 2, 16, 20) };
    private readonly ScrollViewer _taskDetailScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock _taskDrawerCaption = TaskText("任务详情", 15, Chrome.Main, true);
    private Button _taskDrawerBack = null!, _taskDrawerClose = null!;
    private readonly TranslateTransform _taskSlide = new(380, 0);
    private readonly DispatcherTimer _taskDrawerHide = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _taskDrawerOpen;

    private Grid BuildTaskDrawer()
    {
        _taskDetailScroll.Content = _taskDetailContent;
        _taskDrawerBack = Chrome.IconBtn("back", CloseTaskDetails, "返回任务列表  Esc");
        _taskDrawerClose = Chrome.IconBtn("close", CloseTaskDetails, "关闭详情  Esc");
        var heading = TaskColumns("Auto,*,Auto", _taskDrawerBack, _taskDrawerCaption, _taskDrawerClose);
        heading.Margin = new(16, 0, 10, 0);
        var detail = new Grid { RowDefinitions = new("52,*") };
        detail.Children.Add(heading);
        Grid.SetRow(_taskDetailScroll, 1);
        detail.Children.Add(_taskDetailScroll);
        _taskSlide.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(165),
                Easing = new CubicEaseOut()
            }
        };
        _taskDrawer.Children.Add(new Border
        {
            Child = detail,
            Background = Chrome.Surface,
            BorderBrush = Chrome.Line,
            BorderThickness = new(1, 0, 1, 0),
            RenderTransform = _taskSlide
        });
        _taskDrawerHide.Tick += (_, _) =>
        {
            _taskDrawerHide.Stop();
            if (_taskDrawerOpen) return;
            _taskDrawer.IsVisible = false;
            _taskDetailContent.Children.Clear();
        };
        return _taskDrawer;
    }

    private void OnTaskWindowResize(object? sender, SizeChangedEventArgs e) => LayoutTaskDrawer();

    private void LayoutTaskDrawer()
    {
        // Reserve map space alongside wide drawers so the floor and zoom controls remain
        // accessible. Compact windows reuse the task list viewport instead.
        var width = _taskPanel.Bounds.Width;
        var wide = Content is Control workspace && workspace.Bounds.Width >= 1060 && width > 0;
        var margin = wide ? new Thickness(-width, -56, width, 0) : new Thickness(0);
        if (_taskDrawer.Margin != margin) _taskDrawer.Margin = margin;
        _taskDrawerBack.IsVisible = !wide;
        _taskDrawerClose.IsVisible = wide;
        _taskBrowserContent.IsEnabled = wide || !_taskDrawerOpen;
        if (_canvas.Parent is Grid viewport)
            viewport.Margin = new Thickness(0, 0, wide && _taskDrawerOpen && _taskPanel.IsVisible ? width : 0, 0);
        var height = _taskPanel.Bounds.Height;
        _taskAdvanced.MaxHeight = Math.Clamp(height - (_taskFilter.ShowStory ? 310 : 270), 50, 130);
    }

    private void SetTaskDrawerVisible(bool open)
    {
        if (_taskDrawerOpen == open) return;
        _taskDrawerOpen = open;
        LayoutTaskDrawer();
        _taskDrawerHide.Stop();
        _taskDrawer.IsHitTestVisible = open;
        if (open)
        {
            _taskDrawer.IsVisible = true;
            _taskSlide.X = 0;
        }
        else
        {
            _taskSlide.X = Math.Max(360, _taskPanel.Bounds.Width);
            _taskDrawerHide.Start();
        }
    }

    private void RenderTaskDetail(MobileTask? row, bool resetScroll)
    {
        _mobileItems = [];
        _mobileLinks = [];
        _mobileObjectives = [];
        SetTaskDrawerVisible(row != null);
        if (row == null) return;
        var body = _taskDetailContent.Children;
        body.Clear();
        var story = StoryTasks.Get(row.Id);
        _taskDrawerCaption.Text = story == null ? "任务详情" : "主线目标";
        body.Add(TaskText(row.Name, 17, story != null ? TaskOrange : TaskBright, true));
        var entry = _taskModel.Find(row.Id)!;
        if (story != null) body.Add(TaskText(story.Series.Name, 13, TaskOrange));
        else body.Add(TaskText(entry.Metadata.TraderName + "  ·  " + TaskQuery.StateLabel(row.State), 12, TaskSand));

        var destinations = new WrapPanel();
        foreach (var target in _mobileDestinations)
        {
            var jump = TaskButton("前往" + target.Name, () => JumpToTaskMap(target.Key, row.Id));
            jump.Foreground = TaskSand;
            jump.Margin = new(0, 0, 6, 4);
            destinations.Children.Add(jump);
        }
        if (destinations.Children.Count > 0) body.Add(destinations);
        if (_canvas.ProjectedZones.Any(z => z.TaskId == row.Id))
        {
            var hidden = _canvas.HiddenTasks.Contains(row.Id);
            var label = hidden ? "恢复本图点位" : story != null ? "在本图隐藏目标" : "标记本图已完成";
            var done = TaskButton(label, () => ToggleTaskDoneOnMap(row));
            ToolTip.SetTip(done, "只控制本地图的点位显示，不修改游戏任务进度。");
            body.Add(done);
        }
        else if (story == null)
        {
            body.Add(TaskText("当前地图没有该任务的已知点位", 12));
        }

        if (story == null) RenderMerchantObjectives(row.Id);
        else RenderStoryObjectives(row.Id, story);
        RenderTaskLinks(row.Id, story);
        if (resetScroll) _taskDetailScroll.Offset = default;
    }

    private static string TaskItemName(string id) =>
        TarkovData.ItemNames.TryGetValue(id, out var name) ? name : "名称未知 · " + id[..Math.Min(8, id.Length)];

    private void RenderMerchantObjectives(string id)
    {
        var body = _taskDetailContent.Children;
        var objectives = TarkovData.TaskObjectives.GetValueOrDefault(id) ?? [];
        var lines = new List<string>();
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        body.Add(Chrome.Heading("任务目标"));
        foreach (var objective in objectives)
        {
            var line = objective.Description + (objective.Count is > 0 ? $" ×{objective.Count}" : "");
            lines.Add(line);
            var group = new StackPanel { Spacing = 6 };
            group.Children.Add(new SelectableTextBlock
            {
                Text = line,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21,
                Foreground = TaskBright
            });
            if (objective.Items.Count > 0)
            {
                needed.UnionWith(objective.Items);
                group.Children.Add(TaskText("物品  " + string.Join("、", objective.Items.Select(TaskItemName)), 12, TaskSand));
            }
            if (objective.Keys.Count > 0)
            {
                needed.UnionWith(objective.Keys.SelectMany(group => group));
                var groups = objective.Keys.Select(keys => string.Join(" + ", keys.Select(TaskItemName))).Distinct();
                group.Children.Add(TaskText("钥匙  " + string.Join(" 或 ", groups), 12, TaskBlue));
            }
            var number = TaskText(lines.Count.ToString("00"), 12, TaskMuted, true);
            number.Margin = new(0, 2, 4, 0);
            number.VerticalAlignment = VerticalAlignment.Top;
            body.Add(TaskColumns("Auto,*", number, group));
        }
        if (lines.Count == 0) body.Add(TaskText("尚无可显示的目标说明"));
        _mobileObjectives = lines.ToArray();
        _mobileItems = needed.Select(i => new MobileItem(i, TaskItemName(i)))
            .Where(i => !string.IsNullOrWhiteSpace(i.Name)).OrderBy(i => i.Name, StringComparer.CurrentCulture).ToArray();

        body.Add(Chrome.Heading(_mobileItems.Length == 0 ? "所需物品" : "所需物品  ·  点击复制"));
        if (_mobileItems.Length == 0) body.Add(TaskText("未列出物品或钥匙", 12));
        if (_canvas.SpawnPoints.Count > 0) body.Add(TaskText($"本图候选刷新点 {_canvas.SpawnPoints.Count} 个", 12));
        foreach (var item in _mobileItems)
        {
            var copy = TarkovData.ItemNames.ContainsKey(item.Id) ? item.Name : item.Id;
            var button = TaskButton("", () => CopyText(copy));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Content = TaskColumns("Auto,*,Auto", TaskItemIcon(item.Id),
                TaskText(item.Name, 13, TaskBright), Chrome.Icon("copy", 15));
            button.KeyDown += (_, e) =>
            {
                if (e.Key != Key.C || e.KeyModifiers != KeyModifiers.Control) return;
                CopyText(copy);
                e.Handled = true;
            };
            ToolTip.SetTip(button, (copy == item.Id ? "复制物品 ID " : "复制 ") + copy);
            body.Add(button);
        }
    }

    private void RenderStoryObjectives(string id, StoryTasks.TargetInfo story)
    {
        var target = story.Target;
        var lines = new List<string>();
        if (target.Section.Length > 0) lines.Add(target.Section);
        lines.Add(target.Description);
        lines.Add(target.Optional ? "可选目标" : "主线目标");
        lines.Add(target.Zones.Length == 0 ? "这个目标暂时没有可靠坐标。"
            : _canvas.ProjectedZones.Any(z => z.TaskId == id) ? "当前地图已有该目标的点位。"
            : "当前地图没有该目标的坐标。未收录底图的地点暂不能定位。");
        lines.Add("主线只手动显示，不读取日志进度。所需物品请参照目标说明。");
        _mobileObjectives = lines.ToArray();
        foreach (var line in lines.Where(l => l != target.Description))
            _taskDetailContent.Children.Add(TaskText(line, 13));
    }

    private void RenderTaskLinks(string id, StoryTasks.TargetInfo? story)
    {
        var links = new List<MobileLink>();
        var slug = TarkovData.TaskSlug.GetValueOrDefault(id, "");
        var wiki = story?.Series.Wiki ?? TarkovData.TaskWiki.GetValueOrDefault(id, "");
        if (story == null) links.Add(new("中文 Wiki", "https://www.eftarkov.com/task/" + Uri.EscapeDataString(id)));
        if (!string.IsNullOrEmpty(slug)) links.Add(new("tarkov.dev", "https://tarkov.dev/task/" + Uri.EscapeDataString(slug)));
        if (Uri.TryCreate(wiki, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
            links.Add(new("Fandom", wiki));
        _mobileLinks = links.ToArray();
        var custom = Environment.GetEnvironmentVariable("TARKOVMAPLITE_TASK_URL");
        if (!string.IsNullOrWhiteSpace(custom))
            links.Add(new("自定义站点", custom.Replace("{id}", id).Replace("{slug}", slug)));
        if (links.Count == 0) return;
        _taskDetailContent.Children.Add(Chrome.Heading("任务资料"));
        var actions = new WrapPanel();
        foreach (var link in links)
        {
            var button = TaskButton(link.Label, () => OpenLink(link.Url));
            button.Margin = new(0, 0, 6, 4);
            actions.Children.Add(button);
        }
        _taskDetailContent.Children.Add(actions);
    }
}
