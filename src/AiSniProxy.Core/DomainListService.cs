using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AiSniProxy.Core;

public enum DomainListSource
{
    Online,
    Cache,
    Embedded
}

public sealed record DomainListResult(DomainList List, DomainListSource Source, string Url, string? Notice);

public sealed class DomainListService
{
    private const string CacheFileName = "domains.cache.txt";

    // Защита от подмены источника: ограничение размера скачивания.
    private const long MaxListBytes = 2 * 1024 * 1024;

    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly Func<string[]?> _embeddedProvider;

    public DomainListService(string cacheDirectory, HttpClient? httpClient = null, Func<string[]?>? embeddedProvider = null)
    {
        _cacheDirectory = cacheDirectory;
        _httpClient = httpClient ?? new HttpClient();
        _httpClient.Timeout = TimeSpan.FromSeconds(15);
        _embeddedProvider = embeddedProvider ?? EmbeddedFallback.ReadLines;
    }

    public string CachePath => Path.Combine(_cacheDirectory, CacheFileName);

    public bool HasEmbeddedFallback => EmbeddedFallback.HasList;

    public async Task<DomainListResult> LoadAsync(string url, CancellationToken cancellationToken = default)
    {
        var downloaded = await TryDownloadAsync(url, cancellationToken).ConfigureAwait(false);
        if (downloaded.List is not null)
        {
            WriteCache(downloaded.List);
            return new DomainListResult(downloaded.List, DomainListSource.Online, url, downloaded.Notice);
        }

        var cached = TryReadCache();
        if (cached is not null)
        {
            return new DomainListResult(cached, DomainListSource.Cache, url, downloaded.Notice);
        }

        var embedded = TryEmbedded();
        if (embedded is not null)
        {
            return new DomainListResult(embedded, DomainListSource.Embedded, url, downloaded.Notice);
        }

        throw new InvalidOperationException("No usable domain list: download failed, cache is missing, embedded fallback is unavailable.");
    }

    private async Task<(DomainList? List, string? Notice)> TryDownloadAsync(string url, CancellationToken cancellationToken)
    {
        if (!IsAllowedListUrl(url))
        {
            return (null, "The list URL must be HTTPS (plain http is allowed only for 127.0.0.1/localhost)");
        }

        try
        {
            using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"HTTP {(int)response.StatusCode} from the list server");
            }

            if (response.Content.Headers.ContentLength is > MaxListBytes)
            {
                return (null, "The downloaded list is too large (limit 2 MB)");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var text = await ReadCappedAsync(stream, cancellationToken).ConfigureAwait(false);
            if (text is null)
            {
                return (null, "The downloaded list is too large (limit 2 MB)");
            }

            var list = DomainList.Parse(text.Split('\n'));
            if (!list.IsValid)
            {
                return (null, $"The downloaded list is damaged ({list.Count} names)");
            }

            if (list.Count > DomainList.MaxDomains)
            {
                return (null, $"The downloaded list is too large ({list.Count} names, limit {DomainList.MaxDomains})");
            }

            return (list, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "The list server did not answer in time");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            return (null, ex.Message);
        }
    }

    private static async Task<string?> ReadCappedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[65536];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxListBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    // Принимаем только https; обычный http — лишь для локальной проверки на loopback.
    public static bool IsAllowedListUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == "https")
        {
            return true;
        }

        if (uri.Scheme == "http")
        {
            var host = uri.Host.Trim('[', ']');
            return host is "127.0.0.1" or "localhost" or "::1" or "::ffff:127.0.0.1";
        }

        return false;
    }

    private DomainList? TryReadCache()
    {
        try
        {
            if (!File.Exists(CachePath))
            {
                return null;
            }

            var list = DomainList.Parse(File.ReadAllLines(CachePath));
            return list.IsValid ? list : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private DomainList? TryEmbedded()
    {
        try
        {
            var lines = _embeddedProvider();
            return lines is null ? null : DomainList.Parse(lines);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void WriteCache(DomainList list)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            File.WriteAllLines(CachePath, list.ToLines());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
