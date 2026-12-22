using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AiSniProxy.Core;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class ForwardProxyTests : IDisposable
{
    private readonly EchoBackend _backend = new();

    [Fact]
    public async Task Proxy_ConnectRelayRoutesBySni()
    {
        using var tunnel = StartTunnel();
        using var proxy = StartProxy(tunnel.ListenEndPoint!.Port);

        using var client = await ConnectAsync(proxy.ListenEndPoint!.Port);
        await client.Client.SendAsync("CONNECT a.example:443 HTTP/1.1\r\nHost: a.example\r\n\r\n"u8.ToArray(), SocketFlags.None);
        Assert.True((await ReadStatusLineAsync(client.Client)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal));

        var hello = HelloBuilder.Build("a.example");
        await client.Client.SendAsync(hello, SocketFlags.None);
        await DiscardAsync(client.Client, hello.Length);

        await client.Client.SendAsync("through-relay"u8.ToArray(), SocketFlags.None);
        Assert.Equal("through-relay", await ReceiveAllAsync(client.Client, "through-relay".Length));
    }

    [Fact]
    public async Task Proxy_ConnectNonListedGoesDirect()
    {
        using var tunnel = StartTunnel();
        using var proxy = StartProxy(tunnel.ListenEndPoint!.Port);

        using var client = await ConnectAsync(proxy.ListenEndPoint!.Port);
        await client.Client.SendAsync(Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{_backend.Port} HTTP/1.1\r\n\r\n"), SocketFlags.None);
        Assert.True((await ReadStatusLineAsync(client.Client)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal));

        await client.Client.SendAsync("direct-ok"u8.ToArray(), SocketFlags.None);
        Assert.Equal("direct-ok", await ReceiveAllAsync(client.Client, "direct-ok".Length));
    }

    [Fact]
    public async Task Proxy_ConnectUnknownHostReturns502()
    {
        using var tunnel = StartTunnel();
        using var proxy = StartProxy(tunnel.ListenEndPoint!.Port);

        using var client = await ConnectAsync(proxy.ListenEndPoint!.Port);
        await client.Client.SendAsync("CONNECT no-such-host.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), SocketFlags.None);

        Assert.True((await ReadStatusLineAsync(client.Client)).StartsWith("HTTP/1.1 502", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Proxy_ConnectUnreachableRelayReturns502()
    {
        using var proxy = StartProxy(1);

        using var client = await ConnectAsync(proxy.ListenEndPoint!.Port);
        await client.Client.SendAsync("CONNECT a.example:443 HTTP/1.1\r\n\r\n"u8.ToArray(), SocketFlags.None);

        Assert.True((await ReadStatusLineAsync(client.Client)).StartsWith("HTTP/1.1 502", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Proxy_PlainHttpIsRewrittenToOriginForm()
    {
        using var proxy = StartProxy(null);

        var request = $"GET http://127.0.0.1:{_backend.Port}/page?q=42 HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n";
        var firstLineEnd = request.IndexOf('\n');
        var expected = "GET /page?q=42 HTTP/1.1\r\n" + request[(firstLineEnd + 1)..];

        using var client = await ConnectAsync(proxy.ListenEndPoint!.Port);
        await client.Client.SendAsync(Encoding.ASCII.GetBytes(request), SocketFlags.None);
        Assert.Equal(expected, await ReceiveAllAsync(client.Client, expected.Length));
    }

    [Fact]
    public async Task Proxy_MalformedRequestReturns400()
    {
        using var proxy = StartProxy(null);

        using var client = await ConnectAsync(proxy.ListenEndPoint!.Port);
        await client.Client.SendAsync("GARBAGE\r\n\r\n"u8.ToArray(), SocketFlags.None);

        Assert.True((await ReadStatusLineAsync(client.Client)).StartsWith("HTTP/1.1 400", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PacServer_ServesGeneratedScript()
    {
        var list = DomainList.Parse(new[] { "claude.ai", ".google.com" });
        var pac = PacBuilder.Build(list, "127.0.0.1", 8080);

        using var server = new PacServer(new PacServerOptions
        {
            Listen = new IPEndPoint(IPAddress.Loopback, 0),
            PacContent = () => pac,
        });
        server.Start();

        using var client = await ConnectAsync(server.ListenEndPoint!.Port);
        await client.Client.SendAsync("GET /proxy.pac HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray(), SocketFlags.None);
        var response = await ReceiveUntilAsync(client.Client, TimeSpan.FromSeconds(2));

        Assert.Contains("200 OK", response);
        Assert.Contains("FindProxyForURL", response);
        Assert.Contains("\"claude.ai\":1", response);
        Assert.Contains("\"google.com\":1", response);
        Assert.Contains("PROXY 127.0.0.1:8080", response);
        Assert.Contains("DIRECT", response);
    }

    [Fact]
    public void PacBuilder_WalksSuffixesSafely()
    {
        var list = DomainList.Parse(new[] { "claude.ai", ".google.com" });
        var pac = PacBuilder.Build(list, "127.0.0.1", 8080);

        Assert.Contains("labels.slice(i).join('.')", pac);
        Assert.DoesNotContain("notclaude", pac);
    }

    private TunnelServer StartTunnel()
    {
        var backendPort = _backend.Port;
        var server = new TunnelServer(new TunnelServerOptions
        {
            Allowed = DomainList.Parse(new[] { "a.example" }),
            EndpointResolver = (host, _) => ValueTask.FromResult(new[] { new IPEndPoint(IPAddress.Loopback, backendPort) }),
            ConnectTimeoutMs = 3_000,
        });
        server.Start(new IPEndPoint(IPAddress.Loopback, 0));
        return server;
    }

    private ForwardProxy StartProxy(int? relayPort)
    {
        var proxy = new ForwardProxy(new ForwardProxyOptions
        {
            Listen = new IPEndPoint(IPAddress.Loopback, 0),
            RelayEntry = relayPort is null ? null : "127.0.0.1",
            RelayPort = relayPort ?? 443,
            Allowed = DomainList.Parse(new[] { "a.example" }),
            ConnectTimeoutMs = 3_000,
        });
        proxy.Start();
        return proxy;
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        client.Client.NoDelay = true;
        return client;
    }

    private static async Task<string> ReadStatusLineAsync(Socket socket)
    {
        var response = await ReceiveUntilAsync(socket, TimeSpan.FromSeconds(3));
        var lineEnd = response.IndexOf("\r\n", StringComparison.Ordinal);
        return lineEnd < 0 ? response : response[..lineEnd];
    }

    private static async Task<string> ReceiveUntilAsync(Socket socket, TimeSpan timeout)
    {
        var builder = new StringBuilder();
        var buffer = new byte[4096];
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && builder.Length > 64)
            {
                break;
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            wait.CancelAfter((int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds));
            try
            {
                var read = await socket.ReceiveAsync(buffer, SocketFlags.None, wait.Token);
                if (read == 0)
                {
                    break;
                }

                builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return builder.ToString();
    }

    private static async Task DiscardAsync(Socket socket, int length)
    {
        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await socket.ReceiveAsync(buffer.AsMemory(offset), SocketFlags.None);
            if (read == 0)
            {
                throw new InvalidOperationException("The connection closed unexpectedly.");
            }

            offset += read;
        }
    }

    private static async Task<string> ReceiveAllAsync(Socket socket, int length)
    {
        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await socket.ReceiveAsync(buffer.AsMemory(offset), SocketFlags.None);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return Encoding.ASCII.GetString(buffer, 0, offset);
    }

    public void Dispose()
    {
        _backend.Dispose();
        DnsCache.Clear();
    }
}
