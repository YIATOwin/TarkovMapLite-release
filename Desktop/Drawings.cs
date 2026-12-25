using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using System.Text.Json;
using static TarkovMapLite.Chrome;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    private readonly MapDrawings _drawings = new();
    private readonly Button _penButton = new();
    private readonly StackPanel _palette = Row();
    private readonly List<Border> _swatches = [];
    private Button _undo = null!, _redo = null!, _clearFloor = null!;
    private CheckBox? _showDrawings;

    private Control DrawingHeader()
    {
        _drawings.Warning += ShowToast;
        _drawings.Changed += () =>
        {
            RefreshPen();
            _canvas.RefreshDrawing();
            if (Ready) SyncMiniMap();
        };
        _penButton.Click += (_, _) => SetDrawing(!_canvas.Drawing);
        _palette.HorizontalAlignment = HorizontalAlignment.Center;
        _palette.VerticalAlignment = VerticalAlignment.Center;
        _palette.Spacing = 2;
        string[] names = ["红色", "黄色", "绿色", "蓝色", "紫色", "白色"];
        foreach (var index in Enumerable.Range(0, PenLine.Palette.Length))
        {
            var dot = new Border
            {
                Width = 24, Height = 24, CornerRadius = new(12), Padding = new(2),
                BorderThickness = new(2), Child = new Border
                {
                    CornerRadius = new(10), Background = Ink(PenLine.Palette[index])
                }
            };
            _swatches.Add(dot);
            var button = Btn(dot, () => { _canvas.PenColor = index; RefreshPen(); }, "ghost", names[index]);
            Avalonia.Automation.AutomationProperties.SetName(button, names[index]);
            button.Padding = new(0);
            button.Width = 30;
            _palette.Children.Add(button);
        }
        _palette.Children.Add(new Border { Width = 1, Height = 20, Background = Line, Margin = new(6, 0) });
        _palette.Children.Add(_undo = IconBtn("undo", () => _canvas.Drawings?.Undo(), "撤销本图上一次操作  Ctrl+Z"));
        _palette.Children.Add(_redo = IconBtn("redo", () => _canvas.Drawings?.Redo(), "重做  Ctrl+Y"));
        _palette.Children.Add(_clearFloor = IconBtn("clear", () => _canvas.Drawings?.ClearFloor(_canvas.CurrentFloor),
            "清空当前层的手绘标记，可撤销"));
        RefreshPen();
        return new Grid { Children = { _search, _palette } };
    }

    private void SetDrawing(bool on)
    {
        if (_canvas.Drawings is not { } page) return;
        page.Editing = on;
        if (on) page.Show(true);
        _canvas.RefreshDrawing();
        RefreshPen();
        _canvas.Focus();
        if (on) ShowToast("左键画线  ·  右键拖动  ·  Esc 完成");
    }

    private void RefreshPen()
    {
        var page = _canvas.Drawings;
        var editing = _canvas.Drawing;
        if (_palette.IsVisible != editing || _penButton.Content == null)
        {
            _palette.IsVisible = editing;
            _search.IsVisible = !editing;
            _penButton.Classes.Set("primary", editing);
            var tone = editing ? Ink("#14191D") : Sand;
            _penButton.Content = Row(Chrome.Icon(editing ? "check" : "pen", 16, tone),
                Text(editing ? "完成" : "标记", 13, tone, true));
            ToolTip.SetTip(_penButton, editing ? "结束绘制并保留标记  Esc" : "在地图上手绘标记");
        }
        if (_showDrawings != null) _showDrawings.IsChecked = page?.Visible != false;
        for (var i = 0; i < _swatches.Count; i++)
            _swatches[i].BorderBrush = i == _canvas.PenColor ? Main : null;
        _undo.IsEnabled = page?.CanUndo == true;
        _redo.IsEnabled = page?.CanRedo == true;
        _clearFloor.IsEnabled = page?.Lines.Any(s => s.Floor == _canvas.CurrentFloor) == true;
    }

    private bool DrawingKey(KeyEventArgs e)
    {
        if (!_canvas.Drawing || _canvas.Drawings is not { } page) return false;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z)
        {
            if (_canvas.InStroke) _canvas.CancelStroke();
            else page.Undo();
        }
        else if ((e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) ||
            (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z)) page.Redo();
        else return false;
        return true;
    }

    private sealed record PhoneDrawing(string Map, string Layer, string Op, int Color, float[]? Points);

    private void ReadPhoneDrawing(string value)
    {
        if (CurrentMap is not { } map || _canvas.Drawings is not { } page) return;
        PhoneDrawing? request;
        try { request = JsonSerializer.Deserialize<PhoneDrawing>(value, JsonSerializerOptions.Web); }
        catch (JsonException) { return; }
        // A queued command cannot be applied to a map or deck selected after the gesture.
        if (request == null || request.Map != map.Key || request.Layer != _canvas.CurrentLayer) return;
        switch (request.Op)
        {
            case "line" when request.Points != null:
                page.Add(map, new(_canvas.CurrentFloor, request.Color, request.Points));
                break;
            case "undo": page.Undo(); break;
            case "redo": page.Redo(); break;
            case "clear": page.ClearFloor(_canvas.CurrentFloor); break;
        }
    }
}
