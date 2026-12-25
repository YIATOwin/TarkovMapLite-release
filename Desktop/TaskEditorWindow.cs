using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Brush = Avalonia.Media.Brush;
using FontFamily = Avalonia.Media.FontFamily;

namespace TarkovMapLite;

/// <summary>任务维护窗口。任务与地图同时可见，属性、目标、几何和原始修订共享同一份草稿。</summary>
internal sealed partial class TaskEditorWindow : Window
{
    private static readonly IBrush Surface = Brush.Parse("#14191D");
    private static readonly IBrush Accent = Brush.Parse("#E5B878");
    private static readonly IBrush Muted = Brush.Parse("#9FAEBA");
    private static readonly IBrush Edge = Brush.Parse("#2B343B");
    private static readonly IBrush Alert = Brush.Parse("#FF967D");

    private readonly TextBox _search = Input("搜索任务名或 ID");
    private readonly ListBox _tasks = Table(), _objectives = Table(), _zones = Table();
    private readonly TextBox _name = Input(), _trader = Input("游戏中的商人 ID"), _regions = Input("如 lighthouse, reserve"),
        _level = Input("留空表示未知"), _source = Input("资料来源或位置说明");
    private readonly ComboBox _faction = Choice("未知", "通用", "USEC", "BEAR"),
        _kappa = Choice("未知", "必需", "非必需"), _lightkeeper = Choice("未知", "必需", "非必需");
    private readonly TextBox _oid = Input(), _description = Input("目标描述"), _type = Input("如 visit"),
        _quantity = Input("数量"), _items = Input("多个物品 ID 请用逗号分隔"), _keys = Input("如 [[\"钥匙 ID\"]]");
    private readonly TextBox _zoneMap = Input("地图 key"), _zoneFloor = Input("编号"),
        _zoneId = Input("关联目标 ID"), _zoneType = Input("类型");
    private readonly CheckBox _known = new() { Content = "楼层已知" };
    private readonly TextBox _json = new()
    {
        AcceptsReturn = true,
        AcceptsTab = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
        FontSize = 13,
        VerticalContentAlignment = VerticalAlignment.Top,
        Padding = new Thickness(12)
    };
    private readonly ComboBox _map = Choice(), _floor = Choice();
    private readonly CheckBox _place = new() { Content = "右键加点", FontSize = 13 };
    private readonly MapCanvas _canvas = new() { EditorEnabled = true };
    private readonly TextBlock _status = Caption(""), _count = Caption(""), _file = Caption(""),
        _taskName = Caption("", 16), _taskId = Caption(""), _activeObjective = Caption(""), _indicator = Caption("");
    private readonly StackPanel _vertices = new() { Spacing = 5 };
    private readonly StackPanel _objectiveFields = new() { Spacing = 10 }, _zoneFields = new() { Spacing = 10 };
    private readonly List<(TextBox X, TextBox Z)> _vertexInputs = [];
    private readonly Grid _editor = new() { RowDefinitions = new("Auto,*") };
    private readonly Border _sidebar = new() { Background = Surface, Padding = new Thickness(12) };
    private readonly Button[] _tabs;
    private readonly Control[] _pages;
    private readonly Button _reset, _create;
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(170) };

    internal event Action? Saved;

    internal TaskEditorWindow()
    {
        Title = "任务数据维护 · TarkovMapLite";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 1420; Height = 850;
        MinWidth = 940; MinHeight = 530;
        Background = Brush.Parse("#101417");
        Foreground = Brush.Parse("#EBEEE9");
        FontSize = 13;

        _create = Command("新增任务", NewTask);
        _reset = AsyncCommand("撤销修订", async () =>
        {
            if (await Ask("撤销当前任务的修订", "保存后将恢复数据源中的内容。仅存在于本地的任务会被移除。", "撤销修订") == 1)
                ResetTask();
        });
        _pages = [MetadataPage(), ObjectivesPage(), GeometryPage(), JsonPage()];
        _tabs = new[] { "任务", "目标", "点位 / 区域", "修订 JSON" }
            .Select((text, i) => Command(text, () => SwitchTab(i))).ToArray();
        Content = BuildLayout();
        WireEvents();
        _map.ItemsSource = MapPack.Maps;
        _map.SelectedItem = MapPack.Find("lighthouse") ?? MapPack.Maps.First();
        ReloadCatalog();
        if (TaskOverrides.Error.Length != 0) SetStatus(TaskOverrides.Error, true);
        Opened += (_, _) =>
        {
            if (Owner is not Window owner) return;
            Icon = owner.Icon;
            if (WindowStartupLocation == WindowStartupLocation.CenterOwner && Screens.ScreenFromWindow(owner) is { } screen &&
                (Width * screen.Scaling > screen.WorkingArea.Width || (Height + 44) * screen.Scaling > screen.WorkingArea.Height))
                WindowState = WindowState.Maximized;
        };
        Closing += ClosingEditor;
        Closed += (_, _) => { _searchDelay.Stop(); _canvas.Dispose(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                _ = RunAsync(() => Save(false));
            }
        };
    }

    private static TextBox Input(string? watermark = null) =>
        new() { Watermark = watermark, FontSize = 13, MinWidth = 0, MinHeight = 34 };

    private static ComboBox Choice(params string[] choices) => new()
    {
        ItemsSource = choices,
        SelectedIndex = choices.Length == 0 ? -1 : 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        MinWidth = 0,
        MinHeight = 34,
        FontSize = 13
    };

    private static TextBlock Caption(string text, double size = 12) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = Muted,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Muted,
        FontSize = 12,
        LineHeight = 19,
        TextWrapping = TextWrapping.Wrap
    };

    private static ListBox Table()
    {
        var list = new ListBox { Background = Avalonia.Media.Brushes.Transparent, Padding = new Thickness(0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(s => s.OfType<ListBoxItem>())
        {
            Setters = { new Setter(MinHeightProperty, 34d), new Setter(PaddingProperty, new Thickness(9, 5)) }
        });
        list.Styles.Add(new Style(s => s.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brush.Parse("#352F26")) }
        });
        return list;
    }

    private static void Insert(Grid parent, Control control, int column, int row)
    {
        Grid.SetColumn(control, column); Grid.SetRow(control, row); parent.Children.Add(control);
    }

    private static Grid Columns(string sizes, params Control[] controls)
    {
        var grid = new Grid { ColumnDefinitions = new(sizes), ColumnSpacing = 8 };
        for (var i = 0; i < controls.Length; i++) Insert(grid, controls[i], i, 0);
        return grid;
    }

    private static Grid Rows(string sizes, params Control[] controls)
    {
        var grid = new Grid { RowDefinitions = new(sizes), RowSpacing = 10 };
        for (var i = 0; i < controls.Length; i++) Insert(grid, controls[i], 0, i);
        return grid;
    }

    private static Grid Field(string label, Control control) => Columns("76,*", Caption(label, 13), control);

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static Border Panel(Control content, Thickness padding) =>
        new() { Child = content, Background = Surface, Padding = padding };

    private static Button MakeButton(string title, string? style = null)
    {
        var button = new Button
        {
            Content = title,
            Padding = new Thickness(11, 7),
            FontSize = 13,
            MinHeight = 33,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (style != null) button.Classes.Add(style);
        return button;
    }

    private Button Command(string title, Action action, string? style = null)
    {
        var button = MakeButton(title, style);
        button.Click += (_, _) => Guard(action);
        return button;
    }

    private Button AsyncCommand(string title, Func<Task> action, string? style = null)
    {
        var button = MakeButton(title, style);
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private Grid BuildLayout()
    {
        var title = Caption("任务维护", 17);
        title.Foreground = Foreground;
        title.FontWeight = FontWeight.SemiBold;
        _indicator.Foreground = Accent;
        var toolbar = Columns("Auto,Auto,*,Auto,Auto,Auto,Auto", title, _indicator, _file,
            AsyncCommand("打开 JSON", OpenLocal), AsyncCommand("从 Git 读取", OpenRemote),
            AsyncCommand("另存为…", () => Save(true)), AsyncCommand("保存", () => Save(false), "primary"));
        _file.Margin = new Thickness(10, 0);
        _tasks.ItemTemplate = new FuncDataTemplate<Row>((row, _) =>
        {
            if (row == null) return null;
            var name = Caption(row.Name, 13);
            name.Foreground = row.Edited ? Accent : Foreground;
            ToolTip.SetTip(name, row.Name + "\n" + row.Id);
            return name;
        });
        _sidebar.Child = Rows("Auto,Auto,*", Columns("*,Auto", _count, _create), _search, _tasks);
        _map.ItemTemplate = new FuncDataTemplate<MapProjection>((map, _) =>
            new TextBlock { Text = map?.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis });
        var mapToolbar = Columns("1.5*,*,Auto", _map, _floor, _place);
        var map = Rows("Auto,*,Auto,Auto", mapToolbar,
            new Border { Child = _canvas, CornerRadius = new CornerRadius(8), ClipToBounds = true },
            _activeObjective, Hint("拖动点位校准位置 · 中键拖动平移 · 滚轮缩放"));
        map.Margin = new Thickness(10, 2, 10, 4);
        _taskName.Foreground = Foreground;
        _taskName.FontWeight = FontWeight.SemiBold;
        var heading = Columns("*,Auto", Rows("Auto,Auto", _taskName, _taskId), _reset);
        var tabs = Columns("*,*,1.6*,1.45*", _tabs);
        _editor.Children.Add(tabs);
        foreach (var page in _pages)
        {
            page.Margin = new Thickness(0, 14, 0, 0);
            Insert(_editor, page, 0, 1);
        }
        var right = Panel(Rows("Auto,*", heading, _editor), new Thickness(16));
        var body = Columns("224,*,424", _sidebar, map, right);
        body.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 1100;
            body.ColumnDefinitions[0].Width = new GridLength(compact ? 180 : 224);
            body.ColumnDefinitions[2].Width = new GridLength(compact ? 392 : 424);
        };
        var root = Rows("Auto,*,Auto", Panel(toolbar, new Thickness(16, 10)),
            body, Panel(_status, new Thickness(16, 7)));
        return root;
    }

    private Control MetadataPage()
    {
        _source.AcceptsReturn = true;
        _source.Height = 78;
        _source.TextWrapping = TextWrapping.Wrap;
        var fields = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Field("任务名称", _name), Field("商人 ID", _trader), Field("地区", _regions),
                Field("最低等级", _level), Field("阵营", _faction), Field("Kappa", _kappa),
                Field("灯塔商人", _lightkeeper), Field("来源 / 备注", _source),
                Hint("地区填写地图英文标识，多个用逗号分隔。只在填写真实任务 ID 后才能匹配游戏日志，可在“修订 JSON”中修改。")
            }
        };
        return Scroll(fields);
    }

    private Control ObjectivesPage()
    {
        _objectives.Height = 146;
        _objectives.ItemTemplate = new FuncDataTemplate<DetailRow>((row, _) =>
            row == null ? null : Columns("26,*,56", Caption(row.Number), new TextBlock { Text = row.Title, TextTrimming = TextTrimming.CharacterEllipsis }, Caption(row.Meta)));
        _description.AcceptsReturn = true; _description.TextWrapping = TextWrapping.Wrap; _description.Height = 66;
        _items.AcceptsReturn = true; _items.TextWrapping = TextWrapping.Wrap; _items.Height = 56;
        _keys.AcceptsReturn = true; _keys.TextWrapping = TextWrapping.Wrap; _keys.Height = 56;
        _objectiveFields.Children.Add(Field("目标 ID", _oid));
        _objectiveFields.Children.Add(Field("目标描述", _description));
        _objectiveFields.Children.Add(Field("类型 / 数量", Columns("*,80", _type, _quantity)));
        _objectiveFields.Children.Add(Field("物品 ID", _items));
        _objectiveFields.Children.Add(Field("钥匙组", _keys));
        _objectiveFields.Children.Add(Hint("选择目标后即可在地图上为它添加点位。钥匙组使用二维 ID 数组，例如 [[\"钥匙 ID\"]]。"));
        var actions = Columns("*,Auto,Auto", Caption("任务目标"), Command("添加目标", AddObjective), Command("删除目标", DeleteObjective));
        return Scroll(Rows("Auto,Auto,Auto", actions, _objectives, _objectiveFields));
    }

    private Control GeometryPage()
    {
        _zones.Height = 130;
        _zones.ItemTemplate = new FuncDataTemplate<DetailRow>((row, _) =>
            row == null ? null : Columns("26,*,126", Caption(row.Number), new TextBlock { Text = row.Title, TextTrimming = TextTrimming.CharacterEllipsis }, Caption(row.Meta)));
        var actions = Columns("*,Auto,Auto", Caption("开启右键加点后在图上右键"),
            Command("预览位置", () => { Flush(); ListZones(_zoneIndex); }), Command("删除位置", DeleteZone));
        _zoneFields.Children.Add(Field("地图 / 楼层", Columns("*,64,90", _zoneMap, _zoneFloor, _known)));
        _zoneFields.Children.Add(Field("目标 / 类型", Columns("*,94", _zoneId, _zoneType)));
        _zoneFields.Children.Add(Hint("默认层编号为 0。楼层或地图变更后，手工设置将替代原始高度。"));
        _zoneFields.Children.Add(new Border { Height = 1, Background = Edge });
        _zoneFields.Children.Add(Columns("26,*,*,Auto", Caption("#"), Caption("世界 X"), Caption("世界 Z"), Command("新增顶点", AddVertex)));
        _zoneFields.Children.Add(_vertices);
        return Scroll(Rows("Auto,Auto,Auto", actions, _zones, _zoneFields));
    }

    private Control JsonPage()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_json, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_json, ScrollBarVisibility.Auto);
        return Rows("Auto,*,Auto", Hint("编辑整个修订文件。校验后内容进入草稿，保存后应用到主窗口。"), _json,
            Columns("Auto,*", Command("撤回文本修改", LoadJson), Command("校验并应用到草稿", ApplyJson, "primary")));
    }
}
