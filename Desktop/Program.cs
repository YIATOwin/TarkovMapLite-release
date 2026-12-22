using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace TarkovMapLite;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Both generations of the installer copy this single executable as the helper.
        // Worker mode must run before Avalonia loads a display or any application state.
        if (args.Length > 0 && args[0] == "--apply-update")
            return args.Length == 3 ? UpdateInstaller.RunWorkerAsync(args[1], args[2]).GetAwaiter().GetResult() : 1;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Reuse the CPU-side map pixels directly. ANGLE can keep several texture copies of
    // these large floor images alive after a map change, even with a small Skia GPU budget.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect()
        .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
}

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow(desktop.Args ?? []);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
