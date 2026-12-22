using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AiSniProxy.Core;

public sealed class DomainList
{
    public const int MinDomains = 20;
    public const int MaxDomains = 50_000;

    private static readonly Regex NamePattern =
        new(@"^(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*$", RegexOptions.Compiled | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(200));

    private readonly HashSet<string> _exact;
    private readonly List<string> _wildcards;

    private DomainList(HashSet<string> exact, List<string> wildcards, int totalLines)
    {
        _exact = exact;
        _wildcards = wildcards;
        TotalLines = totalLines;
    }

    public IReadOnlyList<string> Wildcards => _wildcards;
    public int TotalLines { get; }
    public int Count => _exact.Count + _wildcards.Count;
    public bool IsValid => Count >= MinDomains;

    public IReadOnlyCollection<string> ExactEntries => _exact;

    public bool Matches(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (host[^1] == '.')
        {
            host = host[..^1];
        }

        var lower = host.ToLowerInvariant();

        if (_exact.Contains(lower))
        {
            return true;
        }

        foreach (var wildcard in _wildcards)
        {
            if ((lower.Length == wildcard.Length && lower == wildcard) ||
                (lower.Length > wildcard.Length &&
                 lower.EndsWith(wildcard, StringComparison.Ordinal) &&
                 lower[lower.Length - wildcard.Length - 1] == '.'))
            {
                return true;
            }
        }

        return false;
    }

    public IEnumerable<string> HostsEntries()
    {
        foreach (var exact in _exact)
        {
            yield return exact;
        }
    }

    public IEnumerable<string> ToLines()
    {
        foreach (var exact in _exact)
        {
            yield return exact;
        }

        foreach (var wildcard in _wildcards)
        {
            yield return $".{wildcard}";
        }
    }

    public static DomainList Parse(IEnumerable<string> lines)
    {
        var exact = new HashSet<string>(StringComparer.Ordinal);
        var wildcards = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;

        foreach (var raw in lines)
        {
            total++;
            var span = CutComment(raw).Trim();
            if (span.Length == 0 || span.Length > 253)
            {
                continue;
            }

            var lower = span.ToString().ToLowerInvariant();

            if (lower.StartsWith('.'))
            {
                var body = lower[1..];
                if (body.Length > 0 && NamePattern.IsMatch(body))
                {
                    wildcards.Add(body);
                }

                continue;
            }

            if (NamePattern.IsMatch(lower))
            {
                exact.Add(lower);
            }
        }

        return new DomainList(exact, [.. wildcards], total);
    }

    public static DomainList Combine(DomainList first, DomainList second)
    {
        var exact = new HashSet<string>(first._exact, StringComparer.Ordinal);
        exact.UnionWith(second._exact);
        var wildcards = new List<string>(first._wildcards);
        var seen = new HashSet<string>(wildcards, StringComparer.Ordinal);
        foreach (var wildcard in second._wildcards)
        {
            if (seen.Add(wildcard))
            {
                wildcards.Add(wildcard);
            }
        }

        return new DomainList(exact, wildcards, first.TotalLines + second.TotalLines);
    }

    private static ReadOnlySpan<char> CutComment(string line)
    {
        var index = line.IndexOf('#');
        return index < 0 ? line : line.AsSpan(0, index);
    }
}
