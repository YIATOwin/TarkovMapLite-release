using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace TarkovMapLite;

internal sealed partial class TaskEditorWindow
{
    private static readonly FilePickerFileType JsonFile = new("任务修订 JSON") { Patterns = ["*.json"] };
    private bool _busy, _canClose;

    private void SetStatus(string message, bool error = false)
    {
        _status.Text = message;
        _status.Foreground = error ? Alert : Muted;
        ToolTip.SetTip(_status, message);
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { _busy = false; }
    }

    private async void ClosingEditor(object? sender, WindowClosingEventArgs e)
    {
        if (_canClose || (!_busy && !_dirty && !_jsonChanged)) return;
        e.Cancel = true;
        await RunAsync(async () =>
        {
            var result = await Ask("有未保存的修订", _jsonChanged
                ? "修订 JSON 尚未应用。可先校验并保存，或返回继续编辑。"
                : "保存后任务与点位会同步到主窗口。放弃更改将丢失本次未保存的编辑。",
                _jsonChanged ? "校验并保存" : "保存", discard: true);
            if (result == 0) return;
            if (result == 1)
            {
                if (_jsonChanged) ApplyJson();
                if (!await Save(false)) return;
            }
            _canClose = true;
            Dispatcher.UIThread.Post(Close);
        });
    }

    // 0 取消，1 确认，2 放弃。关闭按钮和 Escape 均保留所有编辑。
    private Task<int> Ask(string title, string note, string positive, bool discard = false, TextBox? input = null)
    {
        var dialog = new Window
        {
            Title = title,
            Background = Surface,
            Foreground = Foreground,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Width = input == null ? 460 : 620,
            SizeToContent = SizeToContent.Height
        };
        var content = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        content.Children.Add(Hint(note));
        if (input != null) content.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 9 };
        void Add(string label, int result, string? style = null)
        {
            var button = MakeButton(label, style);
            button.Click += (_, _) => dialog.Close(result);
            buttons.Children.Add(button);
        }
        if (discard) Add("放弃更改", 2, "ghost");
        Add("取消", 0);
        Add(positive, 1, "primary");
        content.Children.Add(buttons);
        dialog.Content = content;
        dialog.Opened += (_, _) => input?.Focus();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close(0);
            if (input != null && e.Key == Key.Enter) dialog.Close(1);
        };
        return dialog.ShowDialog<int>(this);
    }

    private async Task<bool> AllowReplace() => !(_dirty || _jsonChanged) ||
        await Ask("替换未保存的草稿", "读取成功后将放弃当前未保存的修改，磁盘上的原文件会保留。", "继续读取") == 1;

    private async Task OpenLocal()
    {
        if (!await AllowReplace()) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开任务修订文件",
            AllowMultiple = false,
            FileTypeFilter = [JsonFile]
        });
        if (files.Count == 0) return;
        using var file = files[0];
        var path = file.TryGetLocalPath() ?? throw new IOException("请选择本地 JSON 文件。");
        var validated = TaskOverrides.Parse(File.ReadAllText(path));
        _path = path;
        ReplaceDocument(validated, false);
        SetStatus("文件已打开。保存后主窗口将使用此文件。");
    }

    private async Task OpenRemote()
    {
        if (!await AllowReplace()) return;
        var input = Input("https://raw.githubusercontent.com/账号/仓库/main/task-overrides.json");
        input.Text = PlayerLocator.GetSetting("taskOverridesUrl") ?? "";
        if (await Ask("从 Git 读取修订", "请输入公开 HTTPS 原始文件地址，例如 GitHub Raw 或 Pages。读取并校验后先生成草稿。", "读取", input: input) != 1) return;
        var url = Value(input);
        var root = (Control)Content!;
        root.IsEnabled = false;
        SetStatus("正在读取远程任务修订…");
        try
        {
            var doc = await TaskOverrides.FetchAsync(url);
            ReplaceDocument(doc, true);
            PlayerLocator.SetSetting("taskOverridesUrl", url);
            SetStatus("远程文件已校验。请保存或另存为本地 JSON。");
        }
        finally { root.IsEnabled = true; }
    }

    private async Task<bool> Save(bool saveAs)
    {
        Flush();
        var path = _path;
        if (saveAs)
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "保存任务修订",
                SuggestedFileName = "task-overrides.json",
                DefaultExtension = "json",
                ShowOverwritePrompt = true,
                FileTypeChoices = [JsonFile]
            });
            if (file == null) return false;
            path = file.TryGetLocalPath() ?? throw new IOException("请保存到本地目录。");
        }
        TaskOverrides.Save(path, _document);
        _path = Path.GetFullPath(path);
        PlayerLocator.SetSetting("taskOverridesFile", _path);
        TarkovData.ReloadTaskOverrides();
        _dirty = false;
        _searchDelay.Stop();
        FilterTasks(TaskId);
        Saved?.Invoke();
        SetStatus("已保存并应用到主窗口 · " + _path);
        return true;
    }
}
