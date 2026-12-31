using Avalonia;

namespace Nuvio.Linux;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (!string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable("NUVIO_TRACE")))
            builder = builder.LogToTrace();
        return builder;
    }
}
