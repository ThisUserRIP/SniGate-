using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using AiSniProxy.App.Services;
using AiSniProxy.Core;

namespace AiSniProxy.App.ViewModels;

public sealed class HostsViewModel : ViewModelBase
{
    private readonly ProxyEngine _engine;
    private bool _busy;
    private string _message = "";
    private bool _messageIsError;
    private bool _isOn;
    private bool _isDamaged;
    private int _entryCount;
    private string _entryAddress = "";
    private string _enabledComment = "";
    private string _hostsPath = "";

    public HostsViewModel(ProxyEngine engine)
    {
        _engine = engine;

        EnableCommand = new RelayCommand(async _ => await EnableAsync(), _ => !_busy);
        DisableCommand = new RelayCommand(async _ => await DisableAsync(), _ => !_busy);
        FlushDnsCommand = new RelayCommand(_ => FlushDns(), _ => !_busy);
        OpenFolderCommand = new RelayCommand(_ => OpenFolder());

        _engine.StateChanged += () => Dispatcher.UIThread.Post(Refresh);
        Dispatcher.UIThread.Post(Refresh);
    }

    public RelayCommand EnableCommand { get; }
    public RelayCommand DisableCommand { get; }
    public RelayCommand FlushDnsCommand { get; }
    public RelayCommand OpenFolderCommand { get; }

    public ObservableCollection<string> SampleNames { get; } = new();
    public ObservableCollection<string> Backups { get; } = new();

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (SetProperty(ref _busy, value))
            {
                EnableCommand.RaiseCanExecuteChanged();
                DisableCommand.RaiseCanExecuteChanged();
            }
        }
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

    public bool IsOn
    {
        get => _isOn;
        private set => SetProperty(ref _isOn, value);
    }

    public bool IsDamaged
    {
        get => _isDamaged;
        private set => SetProperty(ref _isDamaged, value);
    }

    public int EntryCount
    {
        get => _entryCount;
        private set => SetProperty(ref _entryCount, value);
    }

    public string EntryAddress
    {
        get => _entryAddress;
        private set => SetProperty(ref _entryAddress, value);
    }

    public string EnabledComment
    {
        get => _enabledComment;
        private set => SetProperty(ref _enabledComment, value);
    }

    public string HostsPath
    {
        get => _hostsPath;
        private set => SetProperty(ref _hostsPath, value);
    }

    public string StateTitle => IsDamaged
        ? "Блок повреждён"
        : IsOn ? "Режим включён" : "Режим выключен";

    public string StateLine => IsDamaged
        ? "В файле есть открывающая метка без закрывающей. Ничего не изменяйте вручную — выполните восстановление из копии или выключите режим, чтобы очистить блок."
        : IsOn
            ? $"В файле hosts {EntryCount} записей, все перечисленные имена направляются на {EntryAddress}. Обычные сайты работают как раньше."
            : "Файл hosts сейчас не изменён. Включите режим, чтобы направить имена ИИ-сервисов на релей.";

    private async System.Threading.Tasks.Task EnableAsync()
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
                SetMessage("Список доменов недоступен", true);
                return;
            }

            if (Elevation.CanWriteHosts(_engine.Config.EffectiveHostsPath))
            {
                ApplyEnable();
            }
            else if (Elevation.IsWindows && Environment.ProcessPath is { } executable)
            {
                var code = await Elevation.RunElevatedAsync(executable, $"--hosts-apply enable --entry \"{_engine.Config.EntryAddress}\"");
                SetMessage(code == 0 ? "Режим включён через повышенные права" : "Не удалось получить права администратора", code != 0);
            }
            else
            {
                SetMessage("Нужны права администратора (root)", true);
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
            var backup = _engine.Hosts.Enable(_engine.Config.EntryAddress, _engine.List!.HostsEntries());
            DnsFlush.Flush();
            SetMessage($"Включено. Резервная копия: {Path.GetFileName(backup)}", false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or HostsBlockDamagedException)
        {
            SetMessage($"Не удалось включить: {ex.Message}", true);
        }
    }

    private async System.Threading.Tasks.Task DisableAsync()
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
                SetMessage(code == 0 ? "Режим выключен" : "Не удалось получить права администратора", code != 0);
            }
            else
            {
                SetMessage("Нужны права администратора (root)", true);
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
            SetMessage(backup is null ? "Режим уже был выключен" : $"Выключено. Резервная копия: {Path.GetFileName(backup)}", false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or HostsBlockDamagedException)
        {
            SetMessage($"Не удалось выключить: {ex.Message}", true);
        }
    }

    private void FlushDns()
    {
        var result = DnsFlush.Flush();
        SetMessage(result ? "Кэш DNS очищен" : "Системный сброс DNS недоступен на этой платформе", !result);
    }

    private void OpenFolder()
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(HostsPath));
            if (directory is null || !Directory.Exists(directory))
            {
                SetMessage("Папка hosts недоступна", true);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open",
                Arguments = OperatingSystem.IsWindows() ? $"\"{directory}\"" : directory,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            SetMessage("Не удалось открыть папку", true);
        }
    }

    private void SetMessage(string message, bool isError)
    {
        Message = message;
        MessageIsError = isError;
        OnPropertyChanged(nameof(HasMessage));
    }

    private void Refresh()
    {
        var status = _engine.HostsStatus;
        IsOn = status.BlockPresent;
        IsDamaged = status.BlockDamaged;
        EntryCount = status.EntryCount;
        EntryAddress = status.EntryAddresses.FirstOrDefault() ?? _engine.Config.EntryAddress;
        EnabledComment = status.EnabledComment ?? "";
        HostsPath = _engine.Config.EffectiveHostsPath;

        SampleNames.Clear();
        foreach (var name in status.SampleNames)
        {
            SampleNames.Add(name);
        }

        Backups.Clear();
        foreach (var backup in _engine.Hosts.Backups().Reverse().Take(8))
        {
            Backups.Add(Path.GetFileName(backup));
        }

        OnPropertyChanged(nameof(StateTitle));
        OnPropertyChanged(nameof(StateLine));
    }
}
