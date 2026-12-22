using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiSniProxy.Core;

public sealed class AppConfig
{
    public const string DefaultListUrl = "https://chimney.steep-man.ru/ai-sni-proxy/domains.txt";
    public const string DefaultEntryAddress = "84.38.189.217";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string EntryAddress { get; set; } = DefaultEntryAddress;

    public string ListUrl { get; set; } = DefaultListUrl;

    public string? HostsPath { get; set; }

    public int ProxyPort { get; set; } = 8080;

    public int PacPort { get; set; } = 8090;

    public int RelayPort { get; set; } = 443;

    public bool RelayEnabled { get; set; }

    public bool PacEnabled { get; set; } = true;

    public bool ProxyEnabled { get; set; }

    public int ListRefreshHours { get; set; } = 24;

    public List<string> ExtraDomains { get; set; } = new();

    [JsonIgnore]
    public string EffectiveHostsPath => HostsPath is { Length: > 0 } custom ? custom : DefaultHostsPath();

    public static string DefaultHostsPath()
        => OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts")
            : "/etc/hosts";

    public static string DefaultConfigDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            return Path.Combine(appData, "snigate");
        }

        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                return Path.Combine(home, ".config", "snigate");
            }
        }

        return "snigate";
    }

    public static string DefaultConfigPath() => Path.Combine(DefaultConfigDirectory(), "config.json");

    public static AppConfig Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new AppConfig();
            }

            var loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), SerializerOptions);
            return loaded ?? new AppConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppConfig();
        }
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(this, SerializerOptions));
    }
}
