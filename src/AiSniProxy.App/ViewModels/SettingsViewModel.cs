using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using AiSniProxy.App.Services;
using AiSniProxy.Core;

namespace AiSniProxy.App.ViewModels;

public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ProxyEngine _engine;
    private string _entryAddress;
    private string _listUrl;
    private string _hostsPath;
    private string _proxyPort;
    private string _pacPort;
    private string _relayPort;
    private bool _pacEnabled;
    private string _extraDomains;
    private string _message = "";
    private bool _messageIsError;
    private bool _isDemo;

    public SettingsViewModel(ProxyEngine engine)
    {
        _engine = engine;

        SaveCommand = new RelayCommand(async _ => await SaveAsync(), _ => !_busy);
        RefreshListCommand = new RelayCommand(async _ => await RefreshListAsync(), _ => !_busy);
        FlushDnsCommand = new RelayCommand(_ =>
        {
            var ok = DnsFlush.Flush();
            SetMessage(ok ? "Кэш DNS очищен" : "Системный сброс DNS недоступен на этой платформе", !ok);
        });

        _engine.StateChanged += () => Dispatcher.UIThread.Post(LoadFromEngine);
        LoadFromEngine();
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand RefreshListCommand { get; }
    public RelayCommand FlushDnsCommand { get; }

    public string EntryAddress
    {
        get => _entryAddress;
        set => SetProperty(ref _entryAddress, value);
    }

    public string ListUrl
    {
        get => _listUrl;
        set => SetProperty(ref _listUrl, value);
    }

    public string HostsPath
    {
        get => _hostsPath;
        set => SetProperty(ref _hostsPath, value);
    }

    public string ProxyPort
    {
        get => _proxyPort;
        set => SetProperty(ref _proxyPort, value);
    }

    public string PacPort
    {
        get => _pacPort;
        set => SetProperty(ref _pacPort, value);
    }

    public string RelayPort
    {
        get => _relayPort;
        set => SetProperty(ref _relayPort, value);
    }

    public bool PacEnabled
    {
        get => _pacEnabled;
        set => SetProperty(ref _pacEnabled, value);
    }

    public string ExtraDomains
    {
        get => _extraDomains;
        set => SetProperty(ref _extraDomains, value);
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool HasMessage => Message.Length > 0;

    public bool MessageIsError
    {
        get => _messageIsError;
        private set => SetProperty(ref _messageIsError, value);
    }

    public bool IsDemo
    {
        get => _isDemo;
        private set => SetProperty(ref _isDemo, value);
    }

    private bool _busy;

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (SetProperty(ref _busy, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
                RefreshListCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string DefaultHostsHint => $"Системный путь по умолчанию: {AppConfig.DefaultHostsPath()}. Оставьте поле пустым, чтобы использовать его.";

    private void LoadFromEngine()
    {
        var config = _engine.Config;
        _entryAddress = config.EntryAddress;
        _listUrl = config.ListUrl;
        _hostsPath = config.HostsPath ?? "";
        _proxyPort = config.ProxyPort.ToString(CultureInfo.InvariantCulture);
        _pacPort = config.PacPort.ToString(CultureInfo.InvariantCulture);
        _relayPort = config.RelayPort.ToString(CultureInfo.InvariantCulture);
        _pacEnabled = config.PacEnabled;
        _extraDomains = string.Join('\n', config.ExtraDomains);
        _isDemo = App.DemoMode;

        OnPropertyChanged(nameof(EntryAddress));
        OnPropertyChanged(nameof(ListUrl));
        OnPropertyChanged(nameof(HostsPath));
        OnPropertyChanged(nameof(ProxyPort));
        OnPropertyChanged(nameof(PacPort));
        OnPropertyChanged(nameof(RelayPort));
        OnPropertyChanged(nameof(PacEnabled));
        OnPropertyChanged(nameof(ExtraDomains));
        OnPropertyChanged(nameof(IsDemo));
        OnPropertyChanged(nameof(DefaultHostsHint));
    }

    // IP или обычное имя хоста (буквы, цифры, дефисы, точки).
    private static bool IsValidEntryAddress(string value)
    {
        if (System.Net.IPAddress.TryParse(value, out _))
        {
            return true;
        }

        var lower = value.ToLowerInvariant();
        return lower.Length <= 253 && HostPattern.IsMatch(lower);
    }

    private static readonly System.Text.RegularExpressions.Regex HostPattern =
        new(@"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*$",
            System.Text.RegularExpressions.RegexOptions.Compiled,
            TimeSpan.FromMilliseconds(200));

    private async Task SaveAsync()
    {
        if (_engine.IsProxyRunning || _engine.IsTunnelRunning)
        {
            SetMessage("Остановите прокси и релей, прежде чем менять настройки", true);
            return;
        }

        if (!TryParsePort(ProxyPort, out var proxyPort) ||
            !TryParsePort(PacPort, out var pacPort) ||
            !TryParsePort(RelayPort, out var relayPort))
        {
            SetMessage("Порты должны быть числами от 1 до 65535", true);
            return;
        }

        var entry = EntryAddress.Trim();
        if (entry.Length == 0)
        {
            SetMessage("Укажите адрес входной ноды", true);
            return;
        }

        if (!IsValidEntryAddress(entry))
        {
            SetMessage("Адрес входной ноды должен быть IP или именем хоста", true);
            return;
        }

        var listUrl = ListUrl.Trim();
        if (listUrl.Length > 0 && !DomainListService.IsAllowedListUrl(listUrl))
        {
            SetMessage("Адрес списка должен быть HTTPS (http — только 127.0.0.1/localhost)", true);
            return;
        }

        var extra = ExtraDomains
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();

        var config = new AppConfig
        {
            EntryAddress = entry,
            ListUrl = listUrl,
            HostsPath = string.IsNullOrWhiteSpace(HostsPath) ? null : HostsPath.Trim(),
            ProxyPort = proxyPort,
            PacPort = pacPort,
            RelayPort = relayPort,
            PacEnabled = PacEnabled,
            ExtraDomains = extra,
            ListRefreshHours = _engine.Config.ListRefreshHours,
        };

        if (extra.Count > 0)
        {
            var parsed = DomainList.Parse(extra);
            var invalid = extra.Where(name => !parsed.Matches(name) && !name.StartsWith('.')).ToList();
            if (invalid.Count > 0)
            {
                SetMessage($"Похоже на опечатки в именах: {string.Join(", ", invalid.Take(3))}", true);
                return;
            }
        }

        try
        {
            _engine.SaveConfig(config);
        }
        catch (Exception ex)
        {
            SetMessage($"Не удалось сохранить: {ex.Message}", true);
            return;
        }

        if (extra.Count > 0)
        {
            await _engine.LoadListAsync();
        }

        SetMessage("Настройки сохранены", false);
    }

    private async Task RefreshListAsync()
    {
        Busy = true;
        try
        {
            await _engine.LoadListAsync();
            SetMessage($"Список обновлён: {_engine.ListCount} имён ({_engine.ListSource})", false);
            LoadFromEngine();
        }
        finally
        {
            Busy = false;
        }
    }

    private static bool TryParsePort(string text, out int port)
        => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) &&
           port is >= 1 and <= 65535;

    private void SetMessage(string message, bool isError)
    {
        Message = message;
        MessageIsError = isError;
        OnPropertyChanged(nameof(HasMessage));
    }
}
