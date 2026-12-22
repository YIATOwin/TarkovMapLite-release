using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Brushes = Avalonia.Media.Brushes;
using Brush = Avalonia.Media.Brush;
using Option = TarkovMapLite.TaskBrowserModel.Option;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private readonly TaskBrowserModel _taskModel = new();
    private TaskFilter _taskFilter = new();
    private readonly Grid _taskPanel = new();
    private readonly Grid _taskBrowserContent = new() { RowDefinitions = new RowDefinitions("Auto,*") };
    private readonly ListBox _taskList = new() { AutoScrollToSelectedItem = false };
    private readonly Dictionary<string, ComboBox> _taskCombos = new();
    private readonly TextBox _taskSearch = new() { MaxLength = 256, Watermark = "搜索任务、目标、物品或钥匙" };
    private readonly TextBox _taskLevel = new() { MaxLength = 3, Watermark = "角色等级" };
    private readonly Button _taskMore = new(), _taskStoryToggle = new();
    private readonly TextBlock _taskCounter = TaskText("", 12);
    private readonly TextBlock _taskSummary = TaskText("", 12);
    private readonly TextBlock _taskWarning = TaskText("", 12);
    private readonly ScrollViewer _taskAdvanced = new() { IsVisible = false };
    private readonly StackPanel _merchantFilters = new() { Spacing = 6 };
    private readonly ScrollViewer _taskEmptyViewport = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly StackPanel _taskEmpty = new() { Spacing = 10, Margin = new(10, 18) };
    private readonly DispatcherTimer _taskSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _syncingTaskControls, _refreshingTasks;
    private string _currentTaskId = "";

    private static readonly IBrush TaskMuted = Chrome.Muted;
    private static readonly IBrush TaskBright = Chrome.Main;
    private static readonly IBrush TaskSand = Chrome.Sand;
    private static readonly IBrush TaskOrange = Brush.Parse("#FF8758");
    private static readonly IBrush TaskGreen = Brush.Parse("#8DC9AF");
    private static readonly IBrush TaskBlue = Brush.Parse("#8AC5EB");
    private static readonly IBrush TaskRed = Brush.Parse("#F48F89");
    private static readonly IBrush TaskField = Chrome.Raised;
    private static readonly IBrush TaskTag = Brush.Parse("#2A3238");

    private static TextBlock TaskText(string text, double size = 13, IBrush? ink = null, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Foreground = ink ?? TaskMuted,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static Button TaskButton(string text, Action action, bool ghost = false)
    {
        var button = new Button { Content = text, Padding = new(9, 5), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => action();
        if (ghost) button.Classes.Add("ghost");
        return button;
    }

    private static Grid TaskColumns(string widths, params Control[] children)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 6 };
        for (var i = 0; i < children.Length; i++)
        {
            Grid.SetColumn(children[i], i);
            row.Children.Add(children[i]);
        }
        return row;
    }

    private ComboBox TaskChoice(string field, string label)
    {
        var box = new ComboBox
        {
            Name = "task_" + field,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new(8, 4, 24, 4),
            FontSize = 12,
            MaxDropDownHeight = 300,
            PlaceholderText = label,
            ItemTemplate = new FuncDataTemplate<Option>((option, _) => TaskText(option?.Label ?? "", 12, TaskBright)),
            SelectionBoxItemTemplate = new FuncDataTemplate<Option>((option, _) => new TextBlock
            {
                Text = option?.Label ?? "",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) =>
        {
            if (!_syncingTaskControls && box.SelectedItem is Option option) PatchTaskFilter(field, option.Value);
        };
        _taskCombos.Add(field, box);
        return box;
    }

    private Control BuildTasks()
    {
        _taskFilter = TaskFilter.Load(_viewSettings.OnlyActive, _viewSettings.AnyRegion);
        var top = new StackPanel { Margin = new(14, 4, 14, 4), Spacing = 8 };
        AutomationProperties.SetName(_taskSearch, "搜索任务");
        AutomationProperties.SetName(_taskLevel, "角色等级，仅按最低等级筛选");
        ToolTip.SetTip(_taskLevel, "输入 1–100，留空不限。仅比较最低等级，不判断前置任务。");
        _taskSearch.FontSize = 13;
        _taskSearch.InnerLeftContent = new Border { Child = Chrome.Icon("search", 15), Margin = new(9, 0, 0, 0) };
        var clear = Chrome.IconBtn("close", () => { _taskSearch.Text = ""; _taskSearch.Focus(); }, "清空任务搜索");
        clear.IsVisible = false;
        _taskSearch.InnerRightContent = clear;
        _taskSearch.TextChanging += (_, _) => clear.IsVisible = !string.IsNullOrEmpty(_taskSearch.Text);
        _taskLevel.FontSize = 12;
        top.Children.Add(_taskSearch);
        _taskMore.Content = "筛选";
        _taskMore.FontSize = 12;
        _taskMore.HorizontalAlignment = HorizontalAlignment.Stretch;
        _taskMore.Padding = new(6, 4);
        _taskMore.Click += (_, _) =>
        {
            _taskAdvanced.IsVisible = !_taskAdvanced.IsVisible;
            UpdateTaskSummary();
        };
        top.Children.Add(TaskColumns("*,*,62", TaskChoice("region", "地区"), TaskChoice("status", "状态"), _taskMore));

        var advanced = new StackPanel { Spacing = 6 };
        advanced.Children.Add(TaskColumns("*,*", TaskChoice("trader", "商人"), TaskChoice("category", "类别")));
        _merchantFilters.Children.Add(TaskColumns("*,*", TaskChoice("faction", "阵营"), _taskLevel));
        _merchantFilters.Children.Add(TaskColumns("*,*", TaskChoice("kappa", "Kappa 必需性"), TaskChoice("lightkeeper", "灯塔商人必需性")));
        advanced.Children.Add(_merchantFilters);
        _taskAdvanced.Content = advanced;
        _taskAdvanced.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        top.Children.Add(_taskAdvanced);
        top.Children.Add(TaskChoice("storySeries", "主线系列"));
        _taskWarning.Foreground = TaskRed;
        _taskWarning.IsVisible = false;
        top.Children.Add(_taskWarning);
        _taskStoryToggle.FontSize = 12;
        _taskStoryToggle.Padding = new(8, 4);
        _taskStoryToggle.Click += (_, _) => PatchTaskFilter("showStory", (!_taskFilter.ShowStory).ToString());
        ToolTip.SetTip(_taskStoryToggle, "手动显示主线目标。主线不读取日志进度，重启后默认关闭。");
        var reset = TaskButton("重置", () => ChangeTaskFilter(new()), true);
        ToolTip.SetTip(reset, "恢复当前地图的进行中任务");
        top.Children.Add(TaskColumns("*,Auto,Auto", _taskCounter, _taskStoryToggle, reset));
        _taskSummary.Foreground = TaskSand;
        _taskSummary.MaxLines = 2;
        _taskSummary.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(_taskSummary);

        // Avalonia keeps IME preedit in the presenter. Only committed Text changes reach this debounce.
        foreach (var entry in new[] { _taskSearch, _taskLevel })
        {
            entry.TextChanging += (_, _) =>
            {
                if (_syncingTaskControls) return;
                _taskSearchTimer.Stop();
                _taskSearchTimer.Start();
            };
            entry.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                CommitTaskSearch();
                e.Handled = true;
            };
        }
        _taskSearchTimer.Tick += (_, _) => CommitTaskSearch();

        ConfigureTaskList();
        var emptyTitle = TaskText("没有符合条件的任务", 14, TaskBright, true);
        emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var emptyNote = TaskText("如果尚未读取游戏日志，可查看全部状态。", 12);
        emptyNote.HorizontalAlignment = HorizontalAlignment.Center;
        _taskEmpty.Children.Add(emptyTitle);
        _taskEmpty.Children.Add(emptyNote);
        var all = TaskButton("显示本图全部任务", () => ChangeTaskFilter(new TaskFilter { Status = -1 }));
        all.Classes.Add("selected");
        _taskEmpty.Children.Add(all);
        _taskEmpty.Children.Add(TaskButton("重置筛选", () => ChangeTaskFilter(new()), true));
        var body = new Grid { Margin = new(8, 0, 8, 8) };
        body.Children.Add(_taskList);
        _taskEmptyViewport.Content = _taskEmpty;
        body.Children.Add(_taskEmptyViewport);
        Grid.SetRow(body, 1);
        _taskBrowserContent.Children.Add(top);
        _taskBrowserContent.Children.Add(body);
        _taskPanel.Children.Add(_taskBrowserContent);
        _taskPanel.Children.Add(BuildTaskDrawer());
        _taskPanel.SizeChanged += (_, _) => LayoutTaskDrawer();
        if (Content is Control workspace) workspace.SizeChanged += OnTaskWindowResize;
        LayoutTaskDrawer();
        return _taskPanel;
    }

    private void ConfigureTaskList()
    {
        _taskList.Background = Brushes.Transparent;
        _taskList.BorderThickness = new(0);
        _taskList.Padding = new(0);
        _taskList.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        _taskList.ItemTemplate = new FuncDataTemplate<MobileTask>((task, _) => task == null ? null : TaskCard(task));
        _taskList.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12,11,12,9)),
                new Setter(MarginProperty, new Thickness(4,3,6,3)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
                new Setter(TemplatedControl.BackgroundProperty, Brush.Parse("#1B2127")),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(CursorProperty, new Cursor(StandardCursorType.Hand))
            }
        });
        _taskList.SelectionChanged += (_, _) =>
        {
            if (_refreshingTasks) return;
            SetTaskSelection(_taskList.SelectedItem as MobileTask, focus: true);
        };
        void SetRowColor(string state, string color) => _taskList.Styles.Add(
            new Style(x => x.OfType<ListBoxItem>().Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brush.Parse(color)) }
            });
        SetRowColor(":pointerover", "#262F37");
        SetRowColor(":selected", "#393127");
        _taskList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var box = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (box?.Content is not MobileTask task) return;
            var press = e.GetCurrentPoint(box).Properties;
            if (press.IsRightButtonPressed)
            {
                ToggleTaskDoneOnMap(task);
                e.Handled = true;
            }
            else if (press.IsLeftButtonPressed && _currentTaskId == task.Id)
            {
                CloseTaskDetails();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private static Control TaskCard(MobileTask row)
    {
        var content = new StackPanel { Spacing = 6 };
        var story = StoryTasks.IsTask(row.Id);
        var tags = row.Tags ?? [];
        var stateInk = story ? TaskOrange : row.State switch
        {
            TaskState.Started => TaskSand,
            TaskState.Finished => TaskGreen,
            TaskState.Failed => TaskRed,
            _ => TaskMuted
        };
        var title = TaskText(row.Name, 14, TaskBright, true);
        if (story) title.Foreground = TaskOrange;
        content.Children.Add(title);
        if (tags.Length >= 2)
            content.Children.Add(TaskColumns("*,Auto", TaskText(tags[0], 12), TaskText(tags[1], 12, stateInk)));
        var chips = new WrapPanel();
        foreach (var tag in tags.Skip(2))
        {
            var ink = tag.EndsWith("必需") ? TaskSand : tag.StartsWith("本图已") ? TaskGreen : TaskMuted;
            chips.Children.Add(new Border
            {
                Background = TaskTag,
                CornerRadius = new(4),
                Padding = new(6, 2),
                Margin = new(0, 0, 4, 4),
                Child = TaskText(tag, 11.5, ink)
            });
        }
        content.Children.Add(chips);
        ToolTip.SetTip(content, story ? "右键切换本图隐藏" : "右键标记或取消本图已完成");
        return content;
    }

    private void UpdateTaskSummary()
    {
        var storyOnly = _taskFilter.Trader == StoryTasks.TraderId;
        var warning = !storyOnly && _taskModel.UnknownCount > 0 ? $"  ·  {_taskModel.UnknownCount} 项信息不全" : "";
        _taskCounter.Text = $"{_taskModel.Rows.Length} / {_taskModel.Total} 项{warning}";
        _taskCounter.TextTrimming = TextTrimming.CharacterEllipsis;
        _taskCounter.TextWrapping = TextWrapping.NoWrap;
        ToolTip.SetTip(_taskCounter, _taskModel.Summary.Length > 0 ? _taskModel.Summary : "当前结果 / 任务总数");
        _taskMore.Content = _taskAdvanced.IsVisible ? "收起" : "筛选";
        var filtered = _taskModel.AdvancedSummary.Length > 0;
        _taskMore.Classes.Set("selected", _taskAdvanced.IsVisible || filtered);
        _taskSummary.Text = _taskModel.AdvancedSummary;
        _taskSummary.IsVisible = filtered && !_taskAdvanced.IsVisible;
        ToolTip.SetTip(_taskSummary, _taskModel.Summary);
        _taskStoryToggle.Content = _taskFilter.ShowStory ? "关闭主线" : "开启主线";
        _taskStoryToggle.Foreground = _taskFilter.ShowStory ? TaskOrange : TaskMuted;
        _taskStoryToggle.Background = _taskFilter.ShowStory ? Brush.Parse("#422B22") : Brushes.Transparent;
        _taskCombos["storySeries"].IsVisible = _taskFilter.ShowStory;
        _merchantFilters.IsVisible = !storyOnly;
        LayoutTaskDrawer();
        foreach (var name in new[] { "status", "faction", "kappa", "lightkeeper" })
            _taskCombos[name].IsEnabled = !storyOnly;
        _taskLevel.IsEnabled = !storyOnly;
    }
}
