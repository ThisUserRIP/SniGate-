using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AiSniProxy.Core;

public sealed record ForwardProxyOptions
{
    public IPEndPoint Listen { get; init; } = new(IPAddress.Loopback, 8080);
    public string? RelayEntry { get; init; }
    public int RelayPort { get; init; } = 443;
    public DomainList? Allowed { get; init; }
    public int HandshakeTimeoutMs { get; init; } = 10_000;
    public int ConnectTimeoutMs { get; init; } = 5_000;
}

public sealed class ForwardProxy : IDisposable
{
    private readonly ForwardProxyOptions _options;
    private readonly ConcurrentDictionarySet _openSockets = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _lifetime;
    private Task? _acceptLoop;

    public ForwardProxy(ForwardProxyOptions options)
    {
        _options = options;
    }

    public RelayCounters Counters { get; } = new();

    public bool IsRunning => _listener is not null;

    public IPEndPoint? ListenEndPoint { get; private set; }

    public event Action<string>? Log;

    public void Start()
    {
        if (_listener is not null)
        {
            throw new InvalidOperationException("The forward proxy is already running.");
        }

        _lifetime = new CancellationTokenSource();
        _listener = new TcpListener(_options.Listen);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start(512);
        ListenEndPoint = (IPEndPoint)_listener.LocalEndpoint;
        _acceptLoop = AcceptLoopAsync(_lifetime.Token);
    }

    public async Task StopAsync()
    {
        _listener?.Stop();
        _listener = null;
        ListenEndPoint = null;
        _lifetime?.Cancel();
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (Exception)
            {
            }

            _acceptLoop = null;
        }

        foreach (var socket in _openSockets.Drain())
        {
            TryClose(socket);
        }

        _lifetime?.Dispose();
        _lifetime = null;
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener!;
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                break;
            }

            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken lifetime)
    {
        Counters.ConnectionOpened();
        _openSockets.Add(client.Client);
        try
        {
            client.Client.NoDelay = true;
            await ServeAsync(client, lifetime).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
        finally
        {
            _openSockets.Remove(client.Client);
            Counters.ConnectionClosed();
            TryClose(client.Client);
            client.Dispose();
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken lifetime)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var headerEnd = -1;
            var buffered = 0;
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
            {
                handshake.CancelAfter(_options.HandshakeTimeoutMs);
                while (buffered < buffer.Length)
                {
                    headerEnd = FindHeaderEnd(buffer.AsSpan(0, buffered));
                    if (headerEnd >= 0)
                    {
                        break;
                    }

                    var read = await client.Client.ReceiveAsync(buffer.AsMemory(buffered), SocketFlags.None, handshake.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return;
                    }

                    buffered += read;
                }
            }

            if (headerEnd < 0)
            {
                await WriteResponseAsync(client.Client, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", lifetime).ConfigureAwait(false);
                return;
            }

            var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
            var firstLineEnd = headerText.IndexOf('\n');
            if (firstLineEnd < 0)
            {
                await WriteResponseAsync(client.Client, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", lifetime).ConfigureAwait(false);
                return;
            }

            var requestLine = headerText[..firstLineEnd].TrimEnd('\r');
            var parts = requestLine.Split(' ');
            if (parts.Length < 3)
            {
                await WriteResponseAsync(client.Client, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", lifetime).ConfigureAwait(false);
                return;
            }

            var method = parts[0];
            var target = parts[1];

            if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                await ServeConnectAsync(client, target, lifetime).ConfigureAwait(false);
                return;
            }

            await ServePlainAsync(client, buffer, buffered, firstLineEnd, method, target, lifetime).ConfigureAwait(false);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task ServeConnectAsync(TcpClient client, string target, CancellationToken lifetime)
    {
        var (host, port) = ParseHostPort(target);
        if (host is null)
        {
            await WriteResponseAsync(client.Client, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", lifetime).ConfigureAwait(false);
            return;
        }

        var useRelay = _options.RelayEntry is not null &&
                       (_options.Allowed is null || _options.Allowed.Matches(host));

        Socket? upstream;
        try
        {
            upstream = useRelay
                ? await DnsCache.ConnectAsync(_options.RelayEntry!, _options.RelayPort, TimeSpan.FromMilliseconds(_options.ConnectTimeoutMs), lifetime).ConfigureAwait(false)
                : await DnsCache.ConnectAsync(host, port, TimeSpan.FromMilliseconds(_options.ConnectTimeoutMs), lifetime).ConfigureAwait(false);
        }
        catch (Exception)
        {
            upstream = null;
        }

        if (upstream is null)
        {
            await WriteResponseAsync(client.Client, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n", lifetime).ConfigureAwait(false);
            return;
        }

        await WriteResponseAsync(client.Client, "HTTP/1.1 200 Connection established\r\n\r\n", lifetime).ConfigureAwait(false);
        Log?.Invoke($"tunnel {host}:{port} -> {(useRelay ? $"relay {_options.RelayEntry}" : "direct")}");
        using (upstream)
        {
            await StreamRelay.RelayAsync(client.Client, upstream, Counters, lifetime).ConfigureAwait(false);
        }
    }

    private async Task ServePlainAsync(TcpClient client, byte[] buffer, int buffered, int firstLineEnd, string method, string target, CancellationToken lifetime)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
        {
            await WriteResponseAsync(client.Client, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", lifetime).ConfigureAwait(false);
            return;
        }

        var rewritten = $"{method} {uri.PathAndQuery} HTTP/1.1";
        var restStart = firstLineEnd + 1;
        var rest = buffer.AsMemory(restStart, buffered - restStart);

        using var upstream = await DnsCache.ConnectAsync(uri.Host, uri.Port > 0 ? uri.Port : 80, TimeSpan.FromMilliseconds(_options.ConnectTimeoutMs), lifetime).ConfigureAwait(false);
        await upstream.SendAsync(Encoding.ASCII.GetBytes(rewritten + "\r\n"), SocketFlags.None, lifetime).ConfigureAwait(false);
        await upstream.SendAsync(rest, SocketFlags.None, lifetime).ConfigureAwait(false);

        Log?.Invoke($"plain {uri.Host}:{uri.Port} -> direct");
        await StreamRelay.RelayAsync(client.Client, upstream, Counters, lifetime).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(Socket socket, string response, CancellationToken lifetime)
    {
        try
        {
            await socket.SendAsync(Encoding.ASCII.GetBytes(response), SocketFlags.None, lifetime).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static (string? Host, int Port) ParseHostPort(string target)
    {
        var port = 443;
        string host;
        if (target.StartsWith('['))
        {
            var closing = target.IndexOf(']');
            if (closing < 0)
            {
                return (null, 0);
            }

            host = target[1..closing];
            var after = target[(closing + 1)..];
            if (after.StartsWith(':') && !int.TryParse(after[1..], out port))
            {
                return (null, 0);
            }
        }
        else
        {
            var separator = target.LastIndexOf(':');
            if (separator >= 0)
            {
                if (!int.TryParse(target[(separator + 1)..], out port))
                {
                    return (null, 0);
                }

                host = target[..separator];
            }
            else
            {
                host = target;
            }
        }

        return host.Length == 0 ? (null, 0) : (host, port);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> span)
    {
        for (var i = 0; i + 3 < span.Length; i++)
        {
            if (span[i] == 0x0D && span[i + 1] == 0x0A && span[i + 2] == 0x0D && span[i + 3] == 0x0A)
            {
                return i + 4;
            }
        }

        return -1;
    }

    private static void TryClose(Socket socket)
    {
        try
        {
            socket.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private sealed class ConcurrentDictionarySet
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Socket, byte> _items = new();

        public void Add(Socket socket) => _items.TryAdd(socket, 0);

        public void Remove(Socket socket) => _items.TryRemove(socket, out _);

        public System.Collections.Generic.IEnumerable<Socket> Drain()
        {
            foreach (var socket in _items.Keys)
            {
                _items.TryRemove(socket, out _);
                yield return socket;
            }
        }
    }

    public void Dispose()
    {
        _ = StopAsync();
        GC.SuppressFinalize(this);
    }
}
