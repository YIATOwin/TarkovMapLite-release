using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using TaskImage = Avalonia.Controls.Image;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingFormat = System.Drawing.Imaging.PixelFormat;
using PixelFormat = Avalonia.Platform.PixelFormat;

namespace TarkovMapLite;

internal sealed partial class MainWindow
{
    // The item panel and task drawer can show the same id concurrently. One completion notifies
    // every attached image. Detached virtualized rows immediately release their Skia bitmap.
    private readonly Dictionary<string, HashSet<TaskImage>> _taskImageWaiters = new(StringComparer.OrdinalIgnoreCase);

    private Control TaskItemIcon(string id)
    {
        var frame = new Grid { Width = 32, Height = 32, Background = TaskField };
        var icon = new TaskImage { Stretch = Stretch.Uniform };
        var placeholder = Chrome.Icon("items", 16);
        frame.Children.Add(placeholder);
        frame.Children.Add(icon);
        if (id.Length is 0 or > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return frame;
        icon.AttachedToVisualTree += (_, _) =>
        {
            if (_closed || _offline || icon.Source != null) return;
            if (!_taskImageWaiters.TryGetValue(id, out var pending))
                _taskImageWaiters[id] = pending = [];
            pending.Add(icon);
            // Request also returns synchronously for a cache hit or an existing in-flight request.
            if (pending.Count != 1) return;
            ItemImages.Request(id, () => Dispatcher.UIThread.Post(() => DeliverTaskImage(id)));
            DeliverTaskImage(id);
        };
        icon.DetachedFromVisualTree += (_, _) =>
        {
            if (_taskImageWaiters.TryGetValue(id, out var pending))
            {
                pending.Remove(icon);
                if (pending.Count == 0) _taskImageWaiters.Remove(id);
            }
            var prior = icon.Source;
            icon.Source = null;
            (prior as IDisposable)?.Dispose();
            placeholder.IsVisible = true;
        };
        return frame;
    }

    private void DeliverTaskImage(string id)
    {
        if (_closed || !_taskImageWaiters.TryGetValue(id, out var pending)) return;
        foreach (var icon in pending)
        {
            var image = new WriteableBitmap(new PixelSize(80, 80), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            bool ready;
            using (var buffer = image.Lock())
            using (var view = new DrawingBitmap(80, 80, buffer.RowBytes, DrawingFormat.Format32bppPArgb, buffer.Address))
            using (var graphics = Graphics.FromImage(view))
            {
                graphics.Clear(System.Drawing.Color.Transparent);
                ready = ItemImages.Draw(graphics, id, new System.Drawing.Rectangle(0, 0, 80, 80));
            }
            if (!ready) { image.Dispose(); return; }
            icon.Source = image;
            if (icon.Parent is Grid frame) frame.Children[0].IsVisible = false;
        }
        _taskImageWaiters.Remove(id);
    }

    private void ClearTaskThumbnails() => _taskImageWaiters.Clear();
}
