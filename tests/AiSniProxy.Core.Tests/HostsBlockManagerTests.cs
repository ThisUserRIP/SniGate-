using System;
using System.IO;
using System.Linq;
using AiSniProxy.Core;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class HostsBlockManagerTests : IDisposable
{
    private readonly string _directory;
    private readonly string _hostsPath;

    public HostsBlockManagerTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "snigate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _hostsPath = Path.Combine(_directory, "hosts");
    }

    [Fact]
    public void Enable_WritesMarkedBlockAndKeepsOriginalLines()
    {
        File.WriteAllLines(_hostsPath, new[] { "127.0.0.1 localhost", "", "# custom note" });
        var manager = new HostsBlockManager(_hostsPath);

        manager.Enable("84.38.189.217", new[] { "claude.ai", "chatgpt.com" });

        var lines = File.ReadAllLines(_hostsPath);
        Assert.Contains("127.0.0.1 localhost", lines);
        Assert.Contains("# custom note", lines);
        Assert.Contains("84.38.189.217\tclaude.ai", lines);
        Assert.Contains("84.38.189.217\tchatgpt.com", lines);
        Assert.Contains(HostsBlockManager.BeginMark, lines);
        Assert.Contains(HostsBlockManager.EndMark, lines);
    }

    [Fact]
    public void Enable_IsIdempotent()
    {
        File.WriteAllLines(_hostsPath, new[] { "127.0.0.1 localhost" });
        var manager = new HostsBlockManager(_hostsPath);

        manager.Enable("84.38.189.217", new[] { "claude.ai" });
        manager.Enable("5.6.7.8", new[] { "gemini.google.com", "claude.ai" });

        var lines = File.ReadAllLines(_hostsPath);
        Assert.Single(lines, HostsBlockManager.BeginMark);
        Assert.Single(lines, HostsBlockManager.EndMark);
        Assert.Contains("5.6.7.8\tclaude.ai", lines);
        Assert.DoesNotContain("84.38.189.217\tclaude.ai", lines);
    }

    [Fact]
    public void Disable_RestoresOriginalFileByteForByte()
    {
        var original = "127.0.0.1 localhost\r\n# note\r\n";
        File.WriteAllText(_hostsPath, original);
        var manager = new HostsBlockManager(_hostsPath);

        manager.Enable("84.38.189.217", new[] { "claude.ai" });
        manager.Disable();

        Assert.Equal(original, File.ReadAllText(_hostsPath));
    }

    [Fact]
    public void Disable_WithoutBlock_ReturnsNull()
    {
        File.WriteAllLines(_hostsPath, new[] { "127.0.0.1 localhost" });
        var manager = new HostsBlockManager(_hostsPath);

        Assert.Null(manager.Disable());
    }

    [Fact]
    public void Enable_WithDamagedBlock_ThrowsAndLeavesFileUntouched()
    {
        var damaged = $"127.0.0.1 localhost\n{HostsBlockManager.BeginMark}\n84.38.189.217\tclaude.ai\n";
        File.WriteAllText(_hostsPath, damaged);
        var manager = new HostsBlockManager(_hostsPath);

        Assert.Throws<HostsBlockDamagedException>(() => manager.Enable("1.2.3.4", new[] { "claude.ai" }));
        Assert.Throws<HostsBlockDamagedException>(() => manager.Disable());
        Assert.Equal(damaged, File.ReadAllText(_hostsPath));
    }

    [Fact]
    public void Enable_CreatesUniqueBackups()
    {
        File.WriteAllLines(_hostsPath, new[] { "127.0.0.1 localhost" });
        var manager = new HostsBlockManager(_hostsPath);

        manager.Enable("1.2.3.4", new[] { "a.com" });
        manager.Enable("5.6.7.8", new[] { "b.com" });

        var backups = manager.Backups();
        Assert.Equal(2, backups.Count);
        Assert.All(backups, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void Status_ReportsEntriesAndAddress()
    {
        File.WriteAllLines(_hostsPath, new[] { "127.0.0.1 localhost" });
        var manager = new HostsBlockManager(_hostsPath);

        var off = manager.ReadStatus();
        Assert.False(off.BlockPresent);

        manager.Enable("84.38.189.217", new[] { "claude.ai", "chatgpt.com", "claude.ai" });
        var on = manager.ReadStatus();

        Assert.True(on.BlockPresent);
        Assert.False(on.BlockDamaged);
        Assert.Equal(2, on.EntryCount);
        Assert.Equal(new[] { "84.38.189.217" }, on.EntryAddresses);
        Assert.NotNull(on.EnabledComment);
    }

    [Fact]
    public void Status_DetectsDamagedBlock()
    {
        File.WriteAllText(_hostsPath, $"{HostsBlockManager.BeginMark}\n1.2.3.4\ta.com\n");
        var manager = new HostsBlockManager(_hostsPath);

        var status = manager.ReadStatus();

        Assert.True(status.BlockDamaged);
    }

    [Fact]
    public void Enable_PreservesBom()
    {
        File.WriteAllBytes(_hostsPath, new byte[] { 0xEF, 0xBB, 0xBF });
        File.AppendAllText(_hostsPath, "127.0.0.1 localhost\n");
        var manager = new HostsBlockManager(_hostsPath);

        manager.Enable("1.2.3.4", new[] { "claude.ai" });

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(_hostsPath).Take(3));
    }

    [Fact]
    public void Enable_EmptyDomainList_Throws()
    {
        File.WriteAllLines(_hostsPath, new[] { "127.0.0.1 localhost" });
        var manager = new HostsBlockManager(_hostsPath);

        Assert.Throws<InvalidOperationException>(() => manager.Enable("1.2.3.4", Array.Empty<string>()));
    }

    [Fact]
    public void MissingFile_ThrowsFileNotFound()
    {
        var manager = new HostsBlockManager(Path.Combine(_directory, "nope"));

        Assert.False(manager.FileExists);
        Assert.Throws<FileNotFoundException>(() => manager.Enable("1.2.3.4", new[] { "a.com" }));
        Assert.Throws<FileNotFoundException>(() => manager.Disable());
    }

    [Fact]
    public void Backups_WithoutFile_IsEmpty()
    {
        var manager = new HostsBlockManager(Path.Combine(_directory, "nope"));

        Assert.Empty(manager.Backups());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (IOException)
        {
        }
    }
}
