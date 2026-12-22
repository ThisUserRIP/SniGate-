using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AiSniProxy.Core;

public sealed record HostsStatus(
    bool FileExists,
    bool BlockPresent,
    bool BlockDamaged,
    int EntryCount,
    IReadOnlyList<string> EntryAddresses,
    string? EnabledComment,
    IReadOnlyList<string> SampleNames)
{
    public static readonly HostsStatus Missing = new(false, false, false, 0, Array.Empty<string>(), null, Array.Empty<string>());
}

public sealed class HostsBlockDamagedException : Exception
{
    public HostsBlockDamagedException(int begins, int ends)
        : base($"The hosts block is damaged: {begins} begin marks and {ends} end marks. Nothing was changed.")
    {
    }
}

public sealed class HostsBlockManager
{
    public const string BeginMark = "# >>> snigate: begin, do not edit by hand >>>";
    public const string EndMark = "# <<< snigate: end <<<";
    private const string TempSuffix = ".snigate.tmp";

    private readonly string _path;

    public HostsBlockManager(string hostsPath)
    {
        _path = hostsPath;
    }

    public string HostsPath => _path;

    public bool FileExists => File.Exists(_path);

    public HostsStatus ReadStatus()
    {
        if (!FileExists)
        {
            return HostsStatus.Missing;
        }

        var lines = File.ReadAllLines(_path);
        var begins = CountMarks(lines, BeginMark);
        var ends = CountMarks(lines, EndMark);
        var damaged = begins != ends;

        var entries = new List<string>();
        var addresses = new List<string>();
        var sample = new List<string>();
        string? comment = null;

        if (begins > 0 && !damaged)
        {
            var inside = false;
            foreach (var line in lines)
            {
                if (line == BeginMark)
                {
                    inside = true;
                    continue;
                }

                if (line == EndMark)
                {
                    inside = false;
                    continue;
                }

                if (!inside)
                {
                    continue;
                }

                if (line.StartsWith('#'))
                {
                    comment ??= line;
                    continue;
                }

                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length >= 2)
                {
                    entries.Add(parts[1]);
                    if (sample.Count < 12)
                    {
                        sample.Add(parts[1]);
                    }

                    if (!addresses.Contains(parts[0]))
                    {
                        addresses.Add(parts[0]);
                    }
                }
            }
        }

        return new HostsStatus(true, begins > 0, damaged, entries.Count, addresses, comment, sample);
    }

    public string Enable(string entryAddress, IEnumerable<string> domains)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = domains.Where(name => seen.Add(name)).ToArray();
        if (names.Length == 0)
        {
            throw new InvalidOperationException("The domain list is empty.");
        }

        if (!FileExists)
        {
            throw new FileNotFoundException($"No hosts file at {_path}");
        }

        var lines = File.ReadAllLines(_path);
        AssertBlockIntact(lines);
        var encoding = DetectEncoding(_path);
        var backup = CreateBackup();

        var kept = RemoveBlock(lines);
        kept.Add(BeginMark);
        kept.Add($"# snigate: enabled {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}, {names.Length} names -> {entryAddress}");
        foreach (var name in names)
        {
            kept.Add($"{entryAddress}\t{name}");
        }

        kept.Add(EndMark);

        WriteAtomically(kept, encoding);
        return backup;
    }

    public string? Disable()
    {
        if (!FileExists)
        {
            throw new FileNotFoundException($"No hosts file at {_path}");
        }

        var lines = File.ReadAllLines(_path);
        AssertBlockIntact(lines);
        if (!lines.Contains(BeginMark))
        {
            return null;
        }

        var encoding = DetectEncoding(_path);
        var backup = CreateBackup();
        WriteAtomically(RemoveBlock(lines), encoding);
        return backup;
    }

    public IReadOnlyList<string> Backups()
    {
        if (!FileExists)
        {
            return Array.Empty<string>();
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".";
        var name = Path.GetFileName(_path);
        return Directory.GetFiles(directory, $"{name}.bak-sniproxy-*")
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToArray();
    }

    private static int CountMarks(IEnumerable<string> lines, string mark)
        => lines.Count(line => line == mark);

    private static void AssertBlockIntact(IReadOnlyList<string> lines)
    {
        var begins = CountMarks(lines, BeginMark);
        var ends = CountMarks(lines, EndMark);
        if (begins != ends)
        {
            throw new HostsBlockDamagedException(begins, ends);
        }
    }

    private static List<string> RemoveBlock(IReadOnlyList<string> lines)
    {
        var kept = new List<string>(lines.Count);
        var inside = false;
        foreach (var line in lines)
        {
            if (line == BeginMark)
            {
                inside = true;
                continue;
            }

            if (line == EndMark)
            {
                inside = false;
                continue;
            }

            if (!inside)
            {
                kept.Add(line);
            }
        }

        while (kept.Count > 0 && kept[^1].Length == 0)
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return kept;
    }

    private static UTF8Encoding DetectEncoding(string path)
    {
        Span<byte> head = stackalloc byte[3];
        using var stream = File.OpenRead(path);
        var read = stream.Read(head);
        var bom = read == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
        return new UTF8Encoding(bom);
    }

    private string CreateBackup()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var backup = $"{_path}.bak-sniproxy-{stamp}";
        var counter = 1;
        while (File.Exists(backup))
        {
            backup = $"{_path}.bak-sniproxy-{stamp}-{counter}";
            counter++;
        }

        File.Copy(_path, backup);
        return backup;
    }

    private void WriteAtomically(IReadOnlyList<string> lines, UTF8Encoding encoding)
    {
        var (newLine, trailing) = DetectLineEnding();
        var text = string.Join(newLine, lines);
        if (trailing && lines.Count > 0)
        {
            text += newLine;
        }

        var temp = $"{_path}{TempSuffix}";
        File.WriteAllText(temp, text, encoding);
        try
        {
            File.Replace(temp, _path, null, true);
        }
        catch (PlatformNotSupportedException)
        {
            File.WriteAllText(_path, text, encoding);
            File.Delete(temp);
        }
    }

    private (string NewLine, bool TrailingNewline) DetectLineEnding()
    {
        var text = File.ReadAllText(_path);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var trailing = text.Length > 0 && text[^1] == '\n';
        return (newLine, trailing);
    }
}
