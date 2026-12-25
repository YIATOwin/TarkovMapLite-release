using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using ABrush = Avalonia.Media.IBrush;
using AColor = Avalonia.Media.Color;
using Shape = Avalonia.Controls.Shapes.Path;
using Bitmap = Avalonia.Media.Imaging.Bitmap;

namespace TarkovMapLite;

internal enum Section { None, Maps, Layers, Tasks, Keys, Items, Mobile, Settings, Location, MiniMap, Updates, Search }

internal sealed class WorkspaceState : ObservableObject
{
    private Section _panel = Section.Tasks;
    public Section Panel { get => _panel; set => SetProperty(ref _panel, value); }
    private string _mapName = "地图", _location = "等待定位", _poll = "", _data = "";
    public string MapName { get => _mapName; set => SetProperty(ref _mapName, value); }
    public string Location { get => _location; set => SetProperty(ref _location, value); }
    public string Poll { get => _poll; set => SetProperty(ref _poll, value); }
    public string Data { get => _data; set => SetProperty(ref _data, value); }
    public static string Title(Section section) => section switch
    {
        Section.Maps => "选择地图",
        Section.Layers => "地图图层",
        Section.Tasks => "任务",
        Section.Keys => "本图钥匙",
        Section.Items => "物品",
        Section.Mobile => "连接手机",
        Section.Location => "截图定位",
        Section.MiniMap => "悬浮小地图",
        Section.Settings => "设置",
        Section.Updates => "软件更新",
        Section.Search => "搜索结果",
        _ => ""
    };
}

internal static class Chrome
{
    public static ABrush Ink(string hex) => new SolidColorBrush(AColor.Parse(hex));
    public static readonly ABrush Surface = Ink("#14191D"), Raised = Ink("#20272E"), Line = Ink("#293238"),
        Main = Ink("#EBEEE9"), Muted = Ink("#9FAEBA"), Sand = Ink("#E5B878"), Green = Ink("#7FD2B4");
    public static TextBlock Text(string value, double size = 13, ABrush? color = null, bool bold = false) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = color ?? Main,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    public static TextBlock Note(string value) => new()
    {
        Text = value,
        FontSize = 12,
        Foreground = Muted,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 19
    };
    public static TextBlock Heading(string value) => new()
    {
        Text = value,
        FontSize = 12,
        Foreground = Sand,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 10, 0, 3)
    };
    public static StackPanel Stack(params Control[] controls)
    {
        var box = new StackPanel { Spacing = 9 };
        foreach (var c in controls) box.Children.Add(c);
        return box;
    }
    public static StackPanel Row(params Control[] controls)
    {
        var box = Stack(controls); box.Orientation = Orientation.Horizontal; return box;
    }
    public static T At<T>(T c, int col, int row = 0) where T : Control
    { Grid.SetColumn(c, col); Grid.SetRow(c, row); return c; }
    public static Grid GridOf(string columns, params Control[] controls)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 8 };
        for (int i = 0; i < controls.Length; i++) grid.Children.Add(At(controls[i], i));
        return grid;
    }
    public static ScrollViewer Scroll(Control control) => new()
    {
        Content = control,
        Padding = new Thickness(16, 2, 16, 22),
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
    };
    public static Button Btn(object label, Action click, string style = "", string? tip = null)
    {
        var button = new Button { Content = label };
        if (style.Length > 0) button.Classes.Add(style);
        if (tip != null) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }
    public static Button IconBtn(string name, Action click, string tip, string style = "ghost")
    {
        var b = Btn(Icon(name, 18), click, style, tip);
        b.Width = 34; b.Height = 34; b.Padding = new Thickness(0);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }
    public static Border Card(Control child, int pad = 12) => new()
    {
        Background = Raised,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(pad),
        Child = child
    };
    public static Border Rule() => new() { Height = 1, Background = Line, Margin = new Thickness(0, 6) };
    public static CheckBox Check(string label, bool on, Action<bool> changed)
    {
        var check = new CheckBox { Content = label, IsChecked = on };
        check.IsCheckedChanged += (_, _) => changed(check.IsChecked == true);
        return check;
    }

    // Draw at 24 logical units. Using stroke geometry keeps the rail legible at fractional DPI.
    public static Control Icon(string name, double size = 21, ABrush? color = null)
    {
        var path = name switch
        {
            "maps" => "M3 5 L9 3 L15 5 L21 3 V19 L15 21 L9 19 L3 21 Z M9 3 V19 M15 5 V21",
            "layers" => "M2 7 L12 2 L22 7 L12 12 Z M2 12 L12 17 L22 12 M2 17 L12 22 L22 17",
            "tasks" => "M8 5 H6 Q4 5 4 7 V20 Q4 22 6 22 H18 Q20 22 20 20 V7 Q20 5 18 5 H16 M9 2 H15 V7 H9 Z M8 14 L11 17 L16 11",
            "keys" => "M13 12 A6 6 0 1 0 11 10 L2 19 V22 H6 V19 H9 V16 H11 Z M17 7 h.3",
            "items" => "M3 7 L12 2 L21 7 V17 L12 22 L3 17 Z M3 7 L12 12 L21 7 M12 12 V22 M7.5 4.5 L16.5 9.5",
            "settings" => "M3 6 H7 M11 6 H21 M3 12 H14 M18 12 H21 M3 18 H8 M12 18 H21 M11 6 A2 2 0 1 1 7 6 A2 2 0 1 1 11 6 M18 12 A2 2 0 1 1 14 12 A2 2 0 1 1 18 12 M12 18 A2 2 0 1 1 8 18 A2 2 0 1 1 12 18",
            "mobile" => "M8 2 H16 Q19 2 19 5 V19 Q19 22 16 22 H8 Q5 22 5 19 V5 Q5 2 8 2 Z M11 18 H13",
            "search" => "M18 10.5 A7.5 7.5 0 1 0 3 10.5 A7.5 7.5 0 1 0 18 10.5 M16 16 L21 21",
            "locate" => "M20 12 A8 8 0 1 1 4 12 A8 8 0 1 1 20 12 M12 1 V6 M12 18 V23 M1 12 H6 M18 12 H23 M14 12 A2 2 0 1 1 10 12 A2 2 0 1 1 14 12",
            "fit" => "M3 9 V3 H9 M15 3 H21 V9 M21 15 V21 H15 M9 21 H3 V15",
            "pen" => "M4 16 L16 4 Q18 2 20 4 Q22 6 20 8 L8 20 L3 21 Z M14 6 L18 10 M12 21 H21",
            "undo" => "M9 5 L3 11 L9 17 M4 11 H14 Q21 11 21 19",
            "redo" => "M15 5 L21 11 L15 17 M20 11 H10 Q3 11 3 19",
            "clear" => "M3 6 H21 M9 6 V3 H15 V6 M6 6 L7 21 H17 L18 6 M10 10 V17 M14 10 V17",
            "plus" => "M5 12 H19 M12 5 V19",
            "minus" => "M5 12 H19",
            "close" => "M6 6 L18 18 M6 18 L18 6",
            "chevron" => "M6 9 L12 15 L18 9",
            "next" => "M9 6 L15 12 L9 18",
            "back" => "M15 6 L9 12 L15 18",
            "check" => "M4 12 L10 18 L20 6",
            "copy" => "M9 9 H21 V21 H9 Z M5 15 H3 V3 H15 V5",
            "download" => "M12 3 V16 M6 10 L12 16 L18 10 M3 17 V21 H21 V17",
            "compass" => "M18 3 L14.5 15 L3 20 L8 8.5 Z M8 8.5 L14.5 15",
            _ => "M12 3 L21 12 L12 21 L3 12 Z"
        };
        var shape = new Shape
        {
            Data = StreamGeometry.Parse(path),
            Width = 24,
            Height = 24,
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stroke = color ?? Muted
        };
        return new Viewbox { Child = shape, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
    }
}
