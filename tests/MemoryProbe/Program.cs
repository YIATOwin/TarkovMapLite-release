using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TarkovMapLite;
using Bitmap = System.Drawing.Bitmap;
using Image = System.Drawing.Image;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var result = 1;
        TarkovMapLite.Program.BuildAvaloniaApp().SetupWithoutStarting();
        using var quit = new CancellationTokenSource();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var samples = await Measure();
                if (args.Length > 0)
                    File.WriteAllText(args[0], JsonSerializer.Serialize(samples, new JsonSerializerOptions { WriteIndented = true }));
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { quit.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(quit.Token);
        return result;
    }

    private static async Task<List<object>> Measure()
    {
        TarkovData.LoadCached();
        MapMarkers.KindsByCount();
        // A real visual root enables compositor lifetimes and the floor transition timer.
        // No main window, network refresh, screenshot watcher or game logs are required.
        const int width = 1000, height = 800;
        using var canvas = new MapCanvas
        {
            Width = width, Height = height, UseLayoutRounding = false,
            ShowContainers = true, ShowLoot = true, ShowSpawns = true
        };
        var host = new Window
        {
            Width = width, Height = height, Content = canvas,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(-6000, -6000),
            ShowActivated = false, ShowInTaskbar = false, SystemDecorations = SystemDecorations.None
        };
        var samples = new List<object>();

        void Sample(string phase)
        {
            using var process = Process.GetCurrentProcess();
            var normal = process.PrivateMemorySize64;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            process.Refresh();
            var (images, decodedMapBytes, transitionActive) = canvas.RenderMetrics;
            var item = new
            {
                phase, privateBytes = process.PrivateMemorySize64, privateBeforeGC = normal,
                workingBytes = process.WorkingSet64, managedBytes = GC.GetTotalMemory(false),
                decodedMapBytes, images, peakBytes = process.PeakWorkingSet64, transitionActive
            };
            samples.Add(item);
            Console.WriteLine(JsonSerializer.Serialize(item));
        }

        void Paint()
        {
            host.UpdateLayout();
            using var target = new RenderTargetBitmap(new PixelSize(width, height));
            target.Render(canvas);
        }

        async Task Map(string key, string layer = "")
        {
            var map = MapPack.Find(key) ?? throw new InvalidOperationException("Unknown map " + key);
            canvas.SetMap(map, map.DisplayName);
            canvas.SetLayer(layer);
            Paint();
            // Release prior compositor references before sampling the next stable map.
            await Task.Delay(65);
            if (canvas.CurrentLayer != layer || canvas.RenderMetrics.Count < (layer == "" ? 1 : 2))
                throw new InvalidOperationException("Missing image " + key + "/" + layer);
        }

        try
        {
            host.Show();
            await Task.Delay(100);
            Sample("startup-data");
            await Map("reserve");
            Sample("reserve-ground");
            canvas.SetLayer("Bunkers");
            Paint();
            if (!canvas.RenderMetrics.InTransition) throw new InvalidOperationException("No transition");
            Sample("floor-animation-active");
            await Task.Delay(250);
            Paint();
            if (canvas.CurrentLayer != "Bunkers" || canvas.RenderMetrics.InTransition)
                throw new InvalidOperationException("Transition did not finish");
            Sample("reserve-bunker");
            await Map("woods-tiles");
            Sample("woods-after-reserve");
            await Map("interchange-tiles", "Second_Floor");
            Sample("interchange-upper");
            await Map("factory");
            Sample("factory-after-large");
            foreach (var map in MapPack.Maps) await Map(map.Key);
            Sample("after-all-maps");
            await Map("reserve");
            Sample("return-reserve-ground");

            // Exercise the actual item cache decoder, without injecting entries or doing downloads.
            var decode = typeof(ItemImages).GetMethod("Decode", BindingFlags.NonPublic | BindingFlags.Static)!
                .CreateDelegate<Func<byte[], Image?>>();
            var bytes = MakeFixture();
            var thumbnails = new List<Image>();
            try
            {
                for (var i = 0; i < 50; i++)
                {
                    var image = decode(bytes) ?? throw new InvalidOperationException("Decode failed");
                    thumbnails.Add(image);
                    if (image.Width > 128 || image.Height > 128) throw new InvalidOperationException("Unscaled thumbnail");
                }
                Sample("50-synthetic-512px-thumbnails");
            }
            finally { foreach (var image in thumbnails) image.Dispose(); }

            canvas.SetMap(null, "");
            Paint();
            await Task.Delay(100);
            if (canvas.RenderMetrics.Count != 0 || canvas.RenderMetrics.PixelBytes != 0)
                throw new InvalidOperationException("Map cache still holds decoded images");
            Sample("released");
            return samples;
        }
        finally { host.Close(); }
    }

    private static byte[] MakeFixture()
    {
        using var fixture = new Bitmap(512, 512);
        using (var g = Graphics.FromImage(fixture))
        {
            g.Clear(Color.Transparent);
            g.FillEllipse(Brushes.Gold, 30, 30, 450, 450);
            g.DrawRectangle(Pens.Black, 50, 50, 400, 400);
        }
        using var png = new MemoryStream();
        fixture.Save(png, ImageFormat.Png);
        return png.ToArray();
    }
}
