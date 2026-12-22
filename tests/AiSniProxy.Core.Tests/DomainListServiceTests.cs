using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AiSniProxy.Core;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class DomainListServiceTests : IDisposable
{
    private readonly string _cacheDirectory;

    public DomainListServiceTests()
    {
        _cacheDirectory = Path.Combine(Path.GetTempPath(), "snigate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_cacheDirectory);
    }

    [Fact]
    public async Task LoadAsync_UsesOnlineListAndWritesCache()
    {
        var service = new DomainListService(_cacheDirectory, Stub(ValidList()));

        var result = await service.LoadAsync("https://example.test/domains.txt");

        Assert.Equal(DomainListSource.Online, result.Source);
        Assert.Equal(DomainList.MinDomains + 1, result.List.Count);
        Assert.True(File.Exists(service.CachePath));
    }

    [Fact]
    public async Task LoadAsync_FallsBackToCacheWhenServerFails()
    {
        var working = new DomainListService(_cacheDirectory, Stub(ValidList()));
        await working.LoadAsync("https://example.test/domains.txt");

        var broken = new DomainListService(_cacheDirectory, Stub(null));
        var result = await broken.LoadAsync("https://example.test/domains.txt");

        Assert.Equal(DomainListSource.Cache, result.Source);
        Assert.NotNull(result.Notice);
    }

    [Fact]
    public async Task LoadAsync_RejectsTruncatedListAndUsesCache()
    {
        var working = new DomainListService(_cacheDirectory, Stub(ValidList()));
        await working.LoadAsync("https://example.test/domains.txt");

        var truncated = new DomainListService(_cacheDirectory, Stub(string.Join('\n', Enumerable.Range(1, 5).Select(i => $"short{i}.com"))));
        var result = await truncated.LoadAsync("https://example.test/domains.txt");

        Assert.Equal(DomainListSource.Cache, result.Source);
    }

    [Fact]
    public async Task LoadAsync_RejectsNonHttpsListUrl()
    {
        var service = new DomainListService(_cacheDirectory, Stub(ValidList()));

        var result = await service.LoadAsync("http://example.test/domains.txt");

        Assert.NotNull(result.Notice);
        Assert.Contains("HTTPS", result.Notice);
        Assert.NotEqual(DomainListSource.Online, result.Source);
    }

    [Fact]
    public async Task LoadAsync_AllowsLoopbackHttpListUrl()
    {
        var service = new DomainListService(_cacheDirectory, Stub(ValidList()));

        var result = await service.LoadAsync("http://127.0.0.1/domains.txt");

        Assert.Equal(DomainListSource.Online, result.Source);
        Assert.Null(result.Notice);
    }

    [Fact]
    public async Task LoadAsync_RejectsOversizedDownload()
    {
        var huge = string.Join('\n', Enumerable.Range(0, 200_000).Select(i => $"domain{i}.example.com"));
        var service = new DomainListService(_cacheDirectory, Stub(huge));

        var result = await service.LoadAsync("https://example.test/domains.txt");

        Assert.Contains("too large", result.Notice);
        Assert.NotEqual(DomainListSource.Online, result.Source);
    }

    [Fact]
    public async Task LoadAsync_RejectsListWithTooManyEntries()
    {
        var many = string.Join('\n', Enumerable.Range(0, DomainList.MaxDomains + 1).Select(i => $"d{i}.example.com"));
        var service = new DomainListService(_cacheDirectory, Stub(many));

        var result = await service.LoadAsync("https://example.test/domains.txt");

        Assert.Contains("limit", result.Notice);
        Assert.NotEqual(DomainListSource.Online, result.Source);
    }

    [Fact]
    public async Task LoadAsync_UsesEmbeddedFallbackWithoutAnyNetwork()
    {
        var service = new DomainListService(_cacheDirectory, Stub(null));

        var result = await service.LoadAsync("https://example.test/domains.txt");

        Assert.Equal(DomainListSource.Embedded, result.Source);
        Assert.True(result.List.Count >= 800);
        Assert.True(result.List.IsValid);
        Assert.Contains("claude.ai", result.List.ExactEntries);
        Assert.Contains("chatgpt.com", result.List.ExactEntries);
    }

    [Fact]
    public async Task LoadAsync_ThrowsWhenEverythingUnavailable()
    {
        var service = new DomainListService(_cacheDirectory, Stub(null), embeddedProvider: () => null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.LoadAsync("https://example.test/domains.txt"));
    }

    [Fact]
    public async Task LoadAsync_RespectsCancellation()
    {
        var handler = new DelayedStub();
        var service = new DomainListService(_cacheDirectory, new HttpClient(handler));
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.LoadAsync("https://example.test/domains.txt", cts.Token));
    }

    private static string ValidList()
        => string.Join('\n', Enumerable.Range(0, DomainList.MinDomains + 1).Select(i => $"service{i}.example.com")) + '\n';

    private static HttpClient Stub(string? content) => new(new StubHandler(content));

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string? _content;

        public StubHandler(string? content) => _content = content;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_content is null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_content)
            });
        }
    }

    private sealed class DelayedStub : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_cacheDirectory, true);
        }
        catch (IOException)
        {
        }
    }
}
