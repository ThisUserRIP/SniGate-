using System;
using System.Collections.Generic;

namespace AiSniProxy.Core;

public sealed record LogEntry(DateTime Timestamp, string Level, string Message)
{
    public string Format() => $"{Timestamp:HH:mm:ss.fff} [{Level}] {Message}";
}

public sealed class LogService
{
    private const int MaxEntries = 2000;

    private readonly object _lock = new();
    private readonly List<LogEntry> _entries = new(MaxEntries);

    public event Action<LogEntry>? Added;

    public void Add(string level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        lock (_lock)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }
        }

        Added?.Invoke(entry);
    }

    public void Info(string message) => Add("INFO", message);

    public void Warn(string message) => Add("WARN", message);

    public void Error(string message) => Add("ERROR", message);

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_lock)
        {
            return _entries.ToArray();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }
}
