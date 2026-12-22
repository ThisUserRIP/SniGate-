using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using AiSniProxy.Core;

namespace AiSniProxy.App.Services;

public sealed class ProxyEngine : IDisposable
{
    public static ProxyEngine Instance { get; } = new();

    public LogService Log { get; } = new();

    public AppConfig Config { get; private set; } = new();

    public DomainList? List { get; private set; }

    public string ListSource { get; private set; } = "";

    public int ListCount => List?.Count ?? 0;

    public ForwardProxy? Proxy { get; private set; }

    public TunnelServer? Tunnel { get; private set; }

    public PacServer? Pac { get; private set; }

    public bool IsProxyRunning => Proxy?.IsRunning ?? false;

    public bool IsTunnelRunning => Tunnel?.IsRunning ?? false;

    public bool IsPacRunning => Pac?.IsRunning ?? false;

    public string PacUrl => IsPacRunning && Pac?.ListenEndPoint is { } endpoint
        ? $"http://{endpoint.Address}:{endpoint.Port}/proxy.pac"
        : $"http://127.0.0.1:{Config.PacPort}/proxy.pac";

    public string CacheDirectory { get; private set; } = AppConfig.DefaultConfigDirectory();

    public event Action? StateChanged;

    private ProxyEngine()
    {
    }

    public HostsBlockManager Hosts => new(Config.EffectiveHostsPath);

    public HostsStatus HostsStatus => Hosts.ReadStatus();

    public void Initialize(bool demo)
    {
        Config = AppConfig.Load(AppConfig.DefaultConfigPath());
        CacheDirectory = AppConfig.DefaultConfigDirectory();

        if (demo)
        {
            var directory = Path.Combine(Path.GetTempPath(), "snigate-demo", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            Config.HostsPath = Path.Combine(directory, "hosts");
            File.WriteAllText(Config.HostsPath, "# demo hosts file\n127.0.0.1 localhost\n\n# end of demo file\n");
            Config.EntryAddress = "203.0.113.10";
            Config.ProxyPort = 18080;
            Config.PacPort = 18090;
            Config.RelayPort = 18443;
            CacheDirectory = directory;
            LoadEmbeddedList();
            Log.Info("Демо-режим: изменения не затрагивают систему");
        }
        else
        {
            Log.Info("SniGate запущен");
            _ = LoadListAsync();
        }

        StateChanged?.Invoke();
    }

    private void LoadEmbeddedList()
    {
        List = DomainList.Parse(EmbeddedFallback.ReadLines());
        ListSource = "встроенная копия";
        Log.Info($"Список доменов: {List.Count} имён ({ListSource})");
    }

    public async Task LoadListAsync()
    {
        try
        {
            var service = new DomainListService(CacheDirectory);
            var result = await service.LoadAsync(Config.ListUrl).ConfigureAwait(true);
            List = MergeExtras(result.List);
            ListSource = result.Source switch
            {
                DomainListSource.Online => "обновлён из сети",
                DomainListSource.Cache => "из локального кэша",
                _ => "встроенная копия",
            };
            Log.Info($"Список доменов: {List.Count} имён ({ListSource})");
        }
        catch (Exception ex)
        {
            Log.Error($"Не удалось загрузить список доменов: {ex.Message}");
        }

        StateChanged?.Invoke();
    }

    public DomainList MergeExtras(DomainList baseList)
    {
        if (Config.ExtraDomains.Count == 0)
        {
            return baseList;
        }

        var extra = DomainList.Parse(Config.ExtraDomains);
        var merged = DomainList.Combine(baseList, extra);
        Log.Info($"Добавлено пользовательских имён: {extra.Count}");
        return merged;
    }

    public void StartProxy()
    {
        if (IsProxyRunning)
        {
            return;
        }

        if (List is null)
        {
            Log.Warn("Список доменов ещё не загружен");
            return;
        }

        var proxy = new ForwardProxy(new ForwardProxyOptions
        {
            Listen = new IPEndPoint(IPAddress.Loopback, Config.ProxyPort),
            RelayEntry = Config.EntryAddress,
            RelayPort = 443,
            Allowed = List,
        });
        proxy.Log += message => Log.Info(message);
        try
        {
            proxy.Start();
            Proxy = proxy;
            Log.Info($"Локальный прокси запущен: 127.0.0.1:{Config.ProxyPort}");
            if (Config.PacEnabled)
            {
                StartPac();
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Локальный прокси не запущен: {ex.Message}");
        }

        StateChanged?.Invoke();
    }

    public void StopProxy()
    {
        var proxy = Proxy;
        if (proxy is null)
        {
            return;
        }

        Proxy = null;
        StopPac();
        _ = proxy.StopAsync();
        Log.Info("Локальный прокси остановлен");
        StateChanged?.Invoke();
    }

    public void StartPac()
    {
        if (IsPacRunning || List is null)
        {
            return;
        }

        var pac = new PacServer(new PacServerOptions
        {
            Listen = new IPEndPoint(IPAddress.Loopback, Config.PacPort),
            PacContent = () => PacBuilder.Build(List!, "127.0.0.1", Config.ProxyPort),
        });
        try
        {
            pac.Start();
            Pac = pac;
            Log.Info($"PAC-скрипт доступен: {PacUrl}");
        }
        catch (Exception ex)
        {
            Log.Error($"PAC-сервер не запущен: {ex.Message}");
        }

        StateChanged?.Invoke();
    }

    public void StopPac()
    {
        var pac = Pac;
        if (pac is null)
        {
            return;
        }

        Pac = null;
        _ = pac.StopAsync();
        Log.Info("PAC-сервер остановлен");
        StateChanged?.Invoke();
    }

    public void StartTunnel()
    {
        if (IsTunnelRunning)
        {
            return;
        }

        if (List is null)
        {
            Log.Warn("Список доменов ещё не загружен");
            return;
        }

        var tunnel = new TunnelServer(new TunnelServerOptions
        {
            Allowed = List,
            UpstreamPort = 443,
            MaxConnectionsPerClient = 128,
        });
        tunnel.Log += message => Log.Info(message);
        try
        {
            tunnel.Start(new IPEndPoint(IPAddress.Any, Config.RelayPort));
            Tunnel = tunnel;
            Log.Info($"SNI-релей слушает порт {Config.RelayPort}");
        }
        catch (Exception ex)
        {
            Log.Error($"SNI-релей не запущен: {ex.Message}");
        }

        StateChanged?.Invoke();
    }

    public void StopTunnel()
    {
        var tunnel = Tunnel;
        if (tunnel is null)
        {
            return;
        }

        Tunnel = null;
        _ = tunnel.StopAsync();
        Log.Info("SNI-релей остановлен");
        StateChanged?.Invoke();
    }

    public void SaveConfig(AppConfig updated)
    {
        Config = updated;
        Config.Save(AppConfig.DefaultConfigPath());
        Log.Info("Настройки сохранены");
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        StopProxy();
        StopTunnel();
    }
}
