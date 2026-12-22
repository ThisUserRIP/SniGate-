using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using Avalonia.Threading;
using AiSniProxy.App.Services;
using AiSniProxy.App.ViewModels;

namespace AiSniProxy.App;

public sealed record NavItem(string Id, string Title, string Icon, ViewModelBase Page);

public sealed class MainWindowViewModel : ViewModelBase
{
    private NavItem _currentItem;
    private bool _hostsActive;

    public string AppVersion
        => "v" + (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0");
    private string _statusText = "";
    private string _statusDetail = "";

    public MainWindowViewModel()
    {
        var engine = ProxyEngine.Instance;

        Dashboard = new DashboardViewModel(engine, this);
        Domains = new DomainsViewModel(engine);
        Hosts = new HostsViewModel(engine);
        Relay = new RelayViewModel(engine);
        Settings = new SettingsViewModel(engine);
        About = new AboutViewModel();

        Items = new ObservableCollection<NavItem>
        {
            new("dashboard", "Обзор", IconPaths.Dashboard, Dashboard),
            new("domains", "Домены", IconPaths.Domains, Domains),
            new("hosts", "Файл hosts", IconPaths.Hosts, Hosts),
            new("relay", "Ретранслятор", IconPaths.Relay, Relay),
            new("settings", "Настройки", IconPaths.Settings, Settings),
            new("about", "О программе", IconPaths.About, About),
        };

        _currentItem = Items[0];

        engine.StateChanged += () => Dispatcher.UIThread.Post(RefreshStatus);
        Dispatcher.UIThread.Post(RefreshStatus);
    }

    public ObservableCollection<NavItem> Items { get; }

    public DashboardViewModel Dashboard { get; }
    public DomainsViewModel Domains { get; }
    public HostsViewModel Hosts { get; }
    public RelayViewModel Relay { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }

    public string Title => "SniGate — доступ к ИИ-сервисам через SNI-релей";

    public NavItem CurrentItem
    {
        get => _currentItem;
        set
        {
            if (SetProperty(ref _currentItem, value))
            {
                OnPropertyChanged(nameof(CurrentPage));
            }
        }
    }

    public ViewModelBase CurrentPage => CurrentItem.Page;

    public bool HostsActive
    {
        get => _hostsActive;
        private set => SetProperty(ref _hostsActive, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        private set => SetProperty(ref _statusDetail, value);
    }

    public void Navigate(string id)
    {
        var target = Items.FirstOrDefault(item => item.Id == id);
        if (target is not null)
        {
            CurrentItem = target;
        }
    }

    public void RefreshStatus()
    {
        var engine = ProxyEngine.Instance;
        var status = engine.HostsStatus;

        HostsActive = status.BlockPresent && !status.BlockDamaged;

        StatusText = HostsActive
            ? $"hosts: {status.EntryCount} имён → {engine.Config.EntryAddress}"
            : "hosts-режим выключен";

        StatusDetail = engine.IsProxyRunning
            ? $"прокси: 127.0.0.1:{engine.Config.ProxyPort}"
            : "локальный прокси выключен";
    }
}
