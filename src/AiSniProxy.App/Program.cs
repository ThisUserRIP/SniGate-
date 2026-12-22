using System;
using System.Linq;
using System.Threading;
using Avalonia;
using AiSniProxy.App.Services;

namespace AiSniProxy.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--hosts-apply", StringComparison.OrdinalIgnoreCase))
        {
            return HostsCli.Run(args.Skip(1).ToArray());
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
