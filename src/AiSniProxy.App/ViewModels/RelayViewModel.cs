using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using AiSniProxy.App.Services;
using AiSniProxy.Core;

namespace AiSniProxy.App.ViewModels;

public sealed class RelayViewModel : ViewModelBase
{
    private const int MaxLogLines = 400;

    private readonly ProxyEngine _engine;
    private bool _proxyRunning;
    private bool _tunnelRunning;
    private bool _pacRunning;
    private long _connections;
    private long _activeConnections;
    private long _rejected;
    private string _bytesToClient = "0";
    private string _bytesToUpstream = "0";
    private string _pacUrl = "";
    private string _proxyPort = "";
    private string _pacPort = "";
    private string _relayPort = "";

    public RelayViewModel(ProxyEngine engine)
    {
        _engine = engine;

        ToggleProxyCommand = new RelayCommand(_ => ToggleProxy());
        ToggleTunnelCommand = new RelayCommand(_ => ToggleTunnel());
        TogglePacCommand = new RelayCommand(_ => TogglePac());
        CopyPacCommand = new RelayCommand(_ => CopyPacUrl());
        ClearLogCommand = new RelayCommand(_ =>
        {
            LogLines.Clear();
            _engine.Log.Clear();
        });

        _engine.StateChanged += () => Dispatcher.UIThread.Post(Refresh);
        _engine.Log.Added += entry => Dispatcher.UIThread.Post(() =>
        {
            LogLines.Insert(0, entry);
            while (LogLines.Count > MaxLogLines)
            {
                LogLines.RemoveAt(LogLines.Count - 1);
            }
        });

        foreach (var entry in _engine.Log.Snapshot().Reverse())
        {
            LogLines.Add(entry);
        }

        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshCounters());
        timer.Start();

        Dispatcher.UIThread.Post(Refresh);
    }

    public RelayCommand ToggleProxyCommand { get; }
    public RelayCommand ToggleTunnelCommand { get; }
    public RelayCommand TogglePacCommand { get; }
    public RelayCommand CopyPacCommand { get; }
    public RelayCommand ClearLogCommand { get; }

    public ObservableCollection<LogEntry> LogLines { get; } = new();

    public bool ProxyRunning
    {
        get => _proxyRunning;
        set
        {
            if (value != _engine.IsProxyRunning)
            {
                ToggleProxy();
                return;
            }

            SetProperty(ref _proxyRunning, value);
        }
    }

    public bool TunnelRunning
    {
        get => _tunnelRunning;
        set
        {
            if (value != _engine.IsTunnelRunning)
            {
                ToggleTunnel();
                return;
            }

            SetProperty(ref _tunnelRunning, value);
        }
    }

    public bool PacRunning
    {
        get => _pacRunning;
        set
        {
            if (value != _engine.IsPacRunning)
            {
                TogglePac();
                return;
            }

            SetProperty(ref _pacRunning, value);
        }
    }

    public long Connections
    {
        get => _connections;
        private set => SetProperty(ref _connections, value);
    }

    public long ActiveConnections
    {
        get => _activeConnections;
        private set => SetProperty(ref _activeConnections, value);
    }

    public long Rejected
    {
        get => _rejected;
        private set => SetProperty(ref _rejected, value);
    }

    public string BytesToClient
    {
        get => _bytesToClient;
        private set => SetProperty(ref _bytesToClient, value);
    }

    public string BytesToUpstream
    {
        get => _bytesToUpstream;
        private set => SetProperty(ref _bytesToUpstream, value);
    }

    public string PacUrl
    {
        get => _pacUrl;
        private set => SetProperty(ref _pacUrl, value);
    }

    public string ProxyPort
    {
        get => _proxyPort;
        private set => SetProperty(ref _proxyPort, value);
    }

    public string PacPort
    {
        get => _pacPort;
        private set => SetProperty(ref _pacPort, value);
    }

    public string RelayPort
    {
        get => _relayPort;
        private set => SetProperty(ref _relayPort, value);
    }

    public string ProxyStateLine => ProxyRunning
        ? $"Слушает 127.0.0.1:{ProxyPort}. Отдавайте этот адрес браузеру или системе — имена из списка пойдут через релей, остальные напрямую."
        : $"Готов запуститься на 127.0.0.1:{ProxyPort}. Работает по HTTP/CONNECT, ничего не расшифровывает.";

    public string PacStateLine => PacRunning
        ? $"PAC-скрипт отдаётся с {PacUrl} — укажите его в настройках прокси браузера."
        : "PAC-сервер запускается вместе с прокси, если включён в настройках.";

    public string TunnelStateLine => TunnelRunning
        ? $"SNI-релей слушает порт {RelayPort}. Годится для своей машины, домашнего сервера или VPS за границей."
        : $"SNI-релей готов запуститься на порту {RelayPort}. Он маршрутизирует TLS по имени из рукопожатия, не расшифровывая трафик.";

    private void ToggleProxy()
    {
        if (_engine.IsProxyRunning)
        {
            _engine.StopProxy();
        }
        else
        {
            _engine.StartProxy();
        }
    }

    private void ToggleTunnel()
    {
        if (_engine.IsTunnelRunning)
        {
            _engine.StopTunnel();
        }
        else
        {
            _engine.StartTunnel();
        }
    }

    private void TogglePac()
    {
        if (_engine.IsPacRunning)
        {
            _engine.StopPac();
        }
        else
        {
            _engine.StartPac();
        }
    }

    public async void CopyPacUrl()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow);
            if (topLevel?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(PacUrl);
                _engine.Log.Info($"Адрес PAC скопирован: {PacUrl}");
            }
        }
        catch (Exception)
        {
        }
    }

    private void Refresh()
    {
        ProxyRunning = _engine.IsProxyRunning;
        TunnelRunning = _engine.IsTunnelRunning;
        PacRunning = _engine.IsPacRunning;
        PacUrl = _engine.PacUrl;
        ProxyPort = _engine.Config.ProxyPort.ToString(CultureInfo.InvariantCulture);
        PacPort = _engine.Config.PacPort.ToString(CultureInfo.InvariantCulture);
        RelayPort = _engine.Config.RelayPort.ToString(CultureInfo.InvariantCulture);
        RefreshCounters();
        OnPropertyChanged(nameof(ProxyStateLine));
        OnPropertyChanged(nameof(PacStateLine));
        OnPropertyChanged(nameof(TunnelStateLine));
    }

    private void RefreshCounters()
    {
        var counters = _engine.Proxy?.Counters;
        var tunnelCounters = _engine.Tunnel?.Counters;

        if (counters is not null)
        {
            Connections = counters.Connections + (tunnelCounters?.Connections ?? 0);
            ActiveConnections = counters.ActiveConnections + (tunnelCounters?.ActiveConnections ?? 0);
            Rejected = counters.Rejected + (tunnelCounters?.Rejected ?? 0);
            BytesToClient = FormatBytes(counters.BytesToClient + (tunnelCounters?.BytesToClient ?? 0));
            BytesToUpstream = FormatBytes(counters.BytesToUpstream + (tunnelCounters?.BytesToUpstream ?? 0));
        }
        else if (tunnelCounters is not null)
        {
            Connections = tunnelCounters.Connections;
            ActiveConnections = tunnelCounters.ActiveConnections;
            Rejected = tunnelCounters.Rejected;
            BytesToClient = FormatBytes(tunnelCounters.BytesToClient);
            BytesToUpstream = FormatBytes(tunnelCounters.BytesToUpstream);
        }
    }

    private static string FormatBytes(long value)
    {
        return value switch
        {
            >= 1_073_741_824 => $"{(double)value / 1_073_741_824:0.00} ГБ",
            >= 1_048_576 => $"{(double)value / 1_048_576:0.0} МБ",
            >= 1024 => $"{(double)value / 1024:0.0} КБ",
            _ => value.ToString(CultureInfo.InvariantCulture),
        };
    }
}
