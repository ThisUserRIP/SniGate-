using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using AiSniProxy.App.Services;
using AiSniProxy.Core;

namespace AiSniProxy.App.ViewModels;

public sealed class DashboardViewModel : ViewModelBase
{
    private readonly ProxyEngine _engine;
    private readonly MainWindowViewModel _main;
    private bool _busy;
    private string _message = "";
    private bool _messageIsError;
    private bool _hostsOn;
    private bool _hostsDamaged;
    private int _entryCount;
    private int _domainCount;
    private string _entryAddress = "";
    private string _listSource = "";
    private bool _proxyRunning;
    private bool _tunnelRunning;

    public DashboardViewModel(ProxyEngine engine, MainWindowViewModel main)
    {
        _engine = engine;
        _main = main;

        EnableHostsCommand = new RelayCommand(async _ => await EnableHostsAsync(), _ => !_busy);
        DisableHostsCommand = new RelayCommand(async _ => await DisableHostsAsync(), _ => !_busy);
        OpenRelayCommand = new RelayCommand(_ => _main.Navigate("relay"));
        OpenHostsCommand = new RelayCommand(_ => _main.Navigate("hosts"));
        RefreshListCommand = new RelayCommand(async _ => await RefreshListAsync(), _ => !_busy);

        _engine.StateChanged += () => Dispatcher.UIThread.Post(Refresh);
        Dispatcher.UIThread.Post(Refresh);
    }

    public RelayCommand EnableHostsCommand { get; }
    public RelayCommand DisableHostsCommand { get; }
    public RelayCommand OpenRelayCommand { get; }
    public RelayCommand OpenHostsCommand { get; }
    public RelayCommand RefreshListCommand { get; }

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (SetProperty(ref _busy, value))
            {
                EnableHostsCommand.RaiseCanExecuteChanged();
                DisableHostsCommand.RaiseCanExecuteChanged();
                RefreshListCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool MessageIsError
    {
        get => _messageIsError;
        private set => SetProperty(ref _messageIsError, value);
    }

    public bool HasMessage => Message.Length > 0;

    public bool MessageIsSuccess => HasMessage && !MessageIsError;

    public bool HostsOn
    {
        get => _hostsOn;
        private set => SetProperty(ref _hostsOn, value);
    }

    public bool HostsDamaged
    {
        get => _hostsDamaged;
        private set => SetProperty(ref _hostsDamaged, value);
    }

    public bool HostsIdle => !HostsOn && !HostsDamaged;

    public int EntryCount
    {
        get => _entryCount;
        private set => SetProperty(ref _entryCount, value);
    }

    public int DomainCount
    {
        get => _domainCount;
        private set => SetProperty(ref _domainCount, value);
    }

    public string EntryAddress
    {
        get => _entryAddress;
        private set => SetProperty(ref _entryAddress, value);
    }

    public string ListSource
    {
        get => _listSource;
        private set => SetProperty(ref _listSource, value);
    }

    public bool ProxyRunning
    {
        get => _proxyRunning;
        private set => SetProperty(ref _proxyRunning, value);
    }

    public bool TunnelRunning
    {
        get => _tunnelRunning;
        private set => SetProperty(ref _tunnelRunning, value);
    }

    public string HostsStatusLine => HostsDamaged
        ? "Блок в hosts повреждён — откройте страницу «Файл hosts» и выполните восстановление"
        : HostsOn
            ? $"{EntryCount} имён направляются на {EntryAddress}"
            : "Имена сервисов пока идут напрямую";

    private async Task EnableHostsAsync()
    {
        if (Busy)
        {
            return;
        }

        Busy = true;
        try
        {
            if (_engine.List is null)
            {
                await _engine.LoadListAsync();
            }

            if (_engine.List is null)
            {
                SetMessage("Список доменов недоступен — проверьте адрес источника в настройках", true);
                return;
            }

            if (Elevation.CanWriteHosts(_engine.Config.EffectiveHostsPath))
            {
                ApplyEnable();
            }
            else if (Elevation.IsWindows && Environment.ProcessPath is { } executable)
            {
                var arguments = $"--hosts-apply enable --entry \"{_engine.Config.EntryAddress}\"";
                var code = await Elevation.RunElevatedAsync(executable, arguments);
                SetMessage(code == 0
                    ? $"Готово: {_engine.ListCount} имён направлены на {_engine.Config.EntryAddress}. Обновите страницу, чтобы увидеть состояние."
                    : "Windows отказала в повышении прав — запустите приложение от имени администратора", code != 0);
            }
            else
            {
                SetMessage("Для изменения системного файла hosts нужны права администратора (root)", true);
            }
        }
        finally
        {
            Busy = false;
            Dispatcher.UIThread.Post(Refresh);
        }
    }

    private void ApplyEnable()
    {
        try
        {
            var names = _engine.List!.HostsEntries().ToList();
            var backup = _engine.Hosts.Enable(_engine.Config.EntryAddress, names);
            DnsFlush.Flush();
            _engine.Log.Info($"hosts-режим включён: {names.Count} имён → {_engine.Config.EntryAddress}; копия: {backup}");
            SetMessage($"Включено: {names.Count} имён → {_engine.Config.EntryAddress}", false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or HostsBlockDamagedException)
        {
            SetMessage($"Не удалось включить: {ex.Message}", true);
        }
    }

    private async Task DisableHostsAsync()
    {
        if (Busy)
        {
            return;
        }

        Busy = true;
        try
        {
            if (Elevation.CanWriteHosts(_engine.Config.EffectiveHostsPath))
            {
                ApplyDisable();
            }
            else if (Elevation.IsWindows && Environment.ProcessPath is { } executable)
            {
                var code = await Elevation.RunElevatedAsync(executable, "--hosts-apply disable");
                SetMessage(code == 0
                    ? "hosts-режим выключен, имена вернулись к системным адресам"
                    : "Windows отказала в повышении прав — запустите приложение от имени администратора", code != 0);
            }
            else
            {
                SetMessage("Для изменения системного файла hosts нужны права администратора (root)", true);
            }
        }
        finally
        {
            Busy = false;
            Dispatcher.UIThread.Post(Refresh);
        }
    }

    private void ApplyDisable()
    {
        try
        {
            var backup = _engine.Hosts.Disable();
            DnsFlush.Flush();
            _engine.Log.Info(backup is null ? "hosts-режим уже был выключен" : $"hosts-режим выключен; копия: {backup}");
            SetMessage(backup is null ? "hosts-режим уже был выключен" : "Выключено, имена вернулись к системным адресам", false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or HostsBlockDamagedException)
        {
            SetMessage($"Не удалось выключить: {ex.Message}", true);
        }
    }

    private async Task RefreshListAsync()
    {
        if (Busy)
        {
            return;
        }

        Busy = true;
        try
        {
            await _engine.LoadListAsync();
            SetMessage($"Список обновлён: {_engine.ListCount} имён ({_engine.ListSource})", false);
        }
        finally
        {
            Busy = false;
        }
    }

    private void SetMessage(string message, bool isError)
    {
        Message = message;
        MessageIsError = isError;
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(MessageIsSuccess));
    }

    private void Refresh()
    {
        var status = _engine.HostsStatus;
        HostsOn = status.BlockPresent;
        HostsDamaged = status.BlockDamaged;
        EntryCount = status.EntryCount;
        DomainCount = _engine.ListCount;
        EntryAddress = _engine.Config.EntryAddress;
        ListSource = _engine.ListSource;
        ProxyRunning = _engine.IsProxyRunning;
        TunnelRunning = _engine.IsTunnelRunning;
        OnPropertyChanged(nameof(HostsIdle));
        OnPropertyChanged(nameof(HostsStatusLine));
    }
}
