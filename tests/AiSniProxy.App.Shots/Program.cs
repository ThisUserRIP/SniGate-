using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AiSniProxy.App;
using AiSniProxy.App.Services;
using AiSniProxy.Core;

internal static class Program
{
    public static int Main(string[] args)
    {
        var page = GetArg(args, "--page") ?? "dashboard";
        var outPath = GetArg(args, "--out") ?? "shot.png";
        var state = GetArg(args, "--state") ?? "off";

        var builder = AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .LogToTrace();

        builder.SetupWithoutStarting();
        App.DemoMode = true;
        ProxyEngine.Instance.Initialize(true);

        if (state == "on" && ProxyEngine.Instance.List is { } list)
        {
            ProxyEngine.Instance.Hosts.Enable(ProxyEngine.Instance.Config.EntryAddress, list.HostsEntries());
            ProxyEngine.Instance.Log.Info($"hosts-режим включён: {list.Count} имён");
        }

        var window = new MainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        if (page != "dashboard")
        {
            window.ViewModel.Navigate(page);
        }

        Dispatcher.UIThread.RunJobs();
        window.InvalidateVisual();
        Dispatcher.UIThread.RunJobs();

        var directory = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (directory is not null && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Окно авторазмерное (SizeToContent=Height) — снимаем в его фактическом размере.
        var bounds = window.Bounds;
        using var bitmap = new RenderTargetBitmap(
            new PixelSize((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height)),
            new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(outPath);

        Console.WriteLine($"saved: {outPath}");
        return 0;
    }

    private static string? GetArg(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
