using System;
using System.IO;
using AiSniProxy.Core;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class AppConfigTests : IDisposable
{
    private readonly string _directory;
    private readonly string _path;

    public AppConfigTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "snigate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "config.json");
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var config = AppConfig.Load(_path);

        Assert.Equal(AppConfig.DefaultEntryAddress, config.EntryAddress);
        Assert.Equal(AppConfig.DefaultListUrl, config.ListUrl);
        Assert.Equal(8080, config.ProxyPort);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllFields()
    {
        var original = new AppConfig
        {
            EntryAddress = "203.0.113.9",
            ListUrl = "https://mirror.test/domains.txt",
            HostsPath = "/tmp/hosts-test",
            ProxyPort = 8888,
            PacPort = 9999,
            RelayPort = 8443,
            RelayEnabled = true,
            PacEnabled = false,
            ProxyEnabled = true,
            ExtraDomains = { "my-ai.internal", "corp-tool.example" },
        };
        original.Save(_path);

        var loaded = AppConfig.Load(_path);

        Assert.Equal("203.0.113.9", loaded.EntryAddress);
        Assert.Equal("https://mirror.test/domains.txt", loaded.ListUrl);
        Assert.Equal("/tmp/hosts-test", loaded.HostsPath);
        Assert.Equal(8888, loaded.ProxyPort);
        Assert.Equal(9999, loaded.PacPort);
        Assert.Equal(8443, loaded.RelayPort);
        Assert.True(loaded.RelayEnabled);
        Assert.False(loaded.PacEnabled);
        Assert.True(loaded.ProxyEnabled);
        Assert.Equal(new[] { "my-ai.internal", "corp-tool.example" }, loaded.ExtraDomains);
    }

    [Fact]
    public void Load_CorruptedFile_ReturnsDefaults()
    {
        File.WriteAllText(_path, "{ this is not json !!!");

        var config = AppConfig.Load(_path);

        Assert.Equal(AppConfig.DefaultEntryAddress, config.EntryAddress);
        Assert.Equal(8080, config.ProxyPort);
    }

    [Fact]
    public void Load_FileWithComments_IsAccepted()
    {
        File.WriteAllText(_path, "{\n  // custom comment\n  \"ProxyPort\": 9090,\n}");

        var config = AppConfig.Load(_path);

        Assert.Equal(9090, config.ProxyPort);
    }

    [Fact]
    public void EffectiveHostsPath_UsesCustomOverride()
    {
        var config = new AppConfig { HostsPath = "/tmp/custom-hosts" };

        Assert.Equal("/tmp/custom-hosts", config.EffectiveHostsPath);

        config.HostsPath = "";
        Assert.NotEqual("", config.EffectiveHostsPath);
    }

    [Fact]
    public void Save_CreatesMissingDirectories()
    {
        var nested = Path.Combine(_directory, "a", "b", "config.json");

        new AppConfig().Save(nested);

        Assert.True(File.Exists(nested));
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
