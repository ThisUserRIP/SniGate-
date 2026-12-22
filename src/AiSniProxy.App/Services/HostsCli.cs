using System;
using System.IO;
using System.Linq;
using System.Text;
using AiSniProxy.Core;

namespace AiSniProxy.App.Services;

public static class HostsCli
{
    public static int Run(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (Exception)
        {
        }

        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        string? entry = null;
        string? listFile = null;
        string? hostsPath = null;

        for (var i = 1; i < args.Length - 1; i += 2)
        {
            switch (args[i])
            {
                case "--entry":
                    entry = args[i + 1];
                    break;
                case "--list":
                    listFile = args[i + 1];
                    break;
                case "--hosts":
                    hostsPath = args[i + 1];
                    break;
            }
        }

        var config = AppConfig.Load(AppConfig.DefaultConfigPath());
        var path = hostsPath ?? config.EffectiveHostsPath;
        var manager = new HostsBlockManager(path);

        try
        {
            switch (command)
            {
                case "enable":
                    return RunEnable(manager, config, entry, listFile);
                case "disable":
                    return RunDisable(manager);
                default:
                    return RunStatus(manager);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static int RunEnable(HostsBlockManager manager, AppConfig config, string? entry, string? listFile)
    {
        string[] lines;
        if (listFile is not null)
        {
            lines = File.ReadAllLines(listFile);
        }
        else
        {
            var service = new DomainListService(AppConfig.DefaultConfigDirectory());
            lines = service.LoadAsync(config.ListUrl).GetAwaiter().GetResult().List.ToLines().ToArray();
        }

        var list = DomainList.Parse(lines);
        if (config.ExtraDomains.Count > 0)
        {
            list = DomainList.Combine(list, DomainList.Parse(config.ExtraDomains));
        }

        if (!list.IsValid)
        {
            Console.WriteLine($"error: the domain list is too short ({list.Count} names)");
            return 3;
        }

        var backup = manager.Enable(entry ?? config.EntryAddress, list.HostsEntries());
        Console.WriteLine($"enabled: {list.Count} names -> {entry ?? config.EntryAddress}");
        Console.WriteLine($"backup:  {backup}");
        DnsFlush.Flush();
        return 0;
    }

    private static int RunDisable(HostsBlockManager manager)
    {
        var backup = manager.Disable();
        if (backup is null)
        {
            Console.WriteLine("nothing to disable");
            return 0;
        }

        Console.WriteLine("disabled");
        Console.WriteLine($"backup:  {backup}");
        DnsFlush.Flush();
        return 0;
    }

    private static int RunStatus(HostsBlockManager manager)
    {
        var status = manager.ReadStatus();
        if (!status.FileExists)
        {
            Console.WriteLine($"no hosts file at {manager.HostsPath}");
            return 1;
        }

        if (!status.BlockPresent)
        {
            Console.WriteLine("off");
            return 0;
        }

        Console.WriteLine(status.BlockDamaged
            ? "damaged: the snigate block is broken, run disable to clean it up"
            : $"on: {status.EntryCount} names -> {string.Join(", ", status.EntryAddresses)}");
        return 0;
    }
}
