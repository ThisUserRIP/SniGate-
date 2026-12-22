using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using AiSniProxy.App.Services;

namespace AiSniProxy.App.ViewModels;

public sealed class DomainsViewModel : ViewModelBase
{
    private const int MaxVisible = 600;

    private readonly ProxyEngine _engine;
    private string _search = "";
    private int _total;
    private int _matched;
    private string _source = "";

    public DomainsViewModel(ProxyEngine engine)
    {
        _engine = engine;
        _engine.StateChanged += () => Dispatcher.UIThread.Post(Refresh);
        Dispatcher.UIThread.Post(Refresh);
    }

    public ObservableCollection<string> Filtered { get; } = new();

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value))
            {
                ApplyFilter();
            }
        }
    }

    public int Total
    {
        get => _total;
        private set => SetProperty(ref _total, value);
    }

    public int Matched
    {
        get => _matched;
        private set => SetProperty(ref _matched, value);
    }

    public bool Truncated => Matched > Filtered.Count;

    public bool HasItems => Filtered.Count > 0;

    public string Source
    {
        get => _source;
        private set => SetProperty(ref _source, value);
    }

    public string Summary => Total == 0
        ? "Список ещё загружается…"
        : $"{Total} имён · источник: {Source}";

    private void Refresh()
    {
        Total = _engine.ListCount;
        Source = _engine.ListSource;
        OnPropertyChanged(nameof(Summary));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Filtered.Clear();

        var list = _engine.List;
        if (list is null)
        {
            Matched = 0;
            OnPropertyChanged(nameof(Truncated));
            OnPropertyChanged(nameof(HasItems));
            return;
        }

        var query = Search.Trim().ToLowerInvariant();

        var entries = query.Length == 0
            ? list.ExactEntries
            : list.ExactEntries.Where(name => name.Contains(query, StringComparison.Ordinal));

        var wildcards = query.Length == 0
            ? list.Wildcards
            : list.Wildcards.Where(name => name.Contains(query, StringComparison.Ordinal));

        var ordered = entries.OrderBy(static name => name, StringComparer.Ordinal)
            .Concat(wildcards.OrderBy(static name => name, StringComparer.Ordinal).Select(static name => "." + name))
            .ToList();

        Matched = ordered.Count;

        foreach (var name in ordered.Take(MaxVisible))
        {
            Filtered.Add(name);
        }

        OnPropertyChanged(nameof(Truncated));
        OnPropertyChanged(nameof(HasItems));
    }
}
