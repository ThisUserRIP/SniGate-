using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace AiSniProxy.Core;

public sealed record TunnelServerOptions
{
    public DomainList? Allowed { get; init; }
    public int UpstreamPort { get; init; } = 443;
    public int MaxConnectionsPerClient { get; init; } = 100;
    public int HandshakeTimeoutMs { get; init; } = 10_000;
    public int ConnectTimeoutMs { get; init; } = 5_000;
    public Func<string, CancellationToken, ValueTask<IPEndPoint[]>>? EndpointResolver { get; init; }
}

public sealed class TunnelServer : IDisposable
{
    private readonly TunnelServerOptions _options;
    private readonly Dictionary<IPAddress, int> _perClient = new();
    private readonly ConcurrentDictionary<Socket, byte> _openSockets = new();
    private readonly object _perClientLock = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _lifetime;
    private Task? _acceptLoop;

    public TunnelServer(TunnelServerOptions options)
    {
        _options = options;
    }

    public RelayCounters Counters { get; } = new();

    public bool IsRunning => _listener is not null;

    public event Action<string>? Log;

    public IPEndPoint? ListenEndPoint { get; private set; }

    public void Start(IPEndPoint endpoint)
    {
        if (_listener is not null)
        {
            throw new InvalidOperationException("The tunnel server is already running.");
        }

        _lifetime = new CancellationTokenSource();
        _listener = new TcpListener(endpoint);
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

        foreach (var socket in _openSockets.Keys)
        {
            TryClose(socket);
        }

        _openSockets.Clear();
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
        var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
        Counters.ConnectionOpened();
        _openSockets.TryAdd(client.Client, 0);

        try
        {
            if (!TryAcquire(remote))
            {
                Counters.RejectedConnection();
                Log?.Invoke($"dropped {remote}: too many connections");
                return;
            }

            try
            {
                await ServeAsync(client, remote, lifetime).ConfigureAwait(false);
            }
            finally
            {
                Release(remote);
            }
        }
        finally
        {
            _openSockets.TryRemove(client.Client, out _);
            Counters.ConnectionClosed();
            TryClose(client.Client);
            client.Dispose();
        }
    }

    private async Task ServeAsync(TcpClient client, IPAddress remote, CancellationToken lifetime)
    {
        client.Client.NoDelay = true;

        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(SniInspector.MaxRecordSize + 16);
        try
        {
            SniParseResult parsed;
            var buffered = 0;
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
            {
                handshake.CancelAfter(_options.HandshakeTimeoutMs);
                while (true)
                {
                    parsed = SniInspector.Inspect(buffer.AsSpan(0, buffered));
                    if (parsed.Status != SniParseStatus.NeedMoreData)
                    {
                        break;
                    }

                    if (buffered >= buffer.Length)
                    {
                        parsed = new SniParseResult(SniParseStatus.NotTls, null, 0);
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

            var serverName = parsed.ServerName;
            if (parsed.Status != SniParseStatus.Success ||
                serverName is null ||
                (_options.Allowed is not null && !_options.Allowed.Matches(serverName)))
            {
                Counters.RejectedConnection();
                Log?.Invoke($"rejected {remote} sni={serverName ?? "-"}");
                return;
            }

            var resolver = _options.EndpointResolver ?? DefaultResolver;
            var endpoints = await resolver(serverName, lifetime).ConfigureAwait(false);
            using var upstream = await DnsCache.ConnectAsync(SelectAddresses(endpoints), SelectPort(endpoints), TimeSpan.FromMilliseconds(_options.ConnectTimeoutMs), lifetime).ConfigureAwait(false);

            await upstream.SendAsync(buffer.AsMemory(0, buffered), SocketFlags.None, lifetime).ConfigureAwait(false);

            Log?.Invoke($"relay {serverName} <- {remote}");
            await StreamRelay.RelayAsync(client.Client, upstream, Counters, lifetime).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private ValueTask<IPEndPoint[]> DefaultResolver(string host, CancellationToken cancellationToken)
        => ResolveAsync(host, cancellationToken);

    private async ValueTask<IPEndPoint[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        var addresses = await DnsCache.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        var endpoints = new IPEndPoint[addresses.Length];
        for (var i = 0; i < addresses.Length; i++)
        {
            endpoints[i] = new IPEndPoint(addresses[i], _options.UpstreamPort);
        }

        return endpoints;
    }

    private static IPAddress[] SelectAddresses(IPEndPoint[] endpoints)
        => Array.ConvertAll(endpoints, static e => e.Address);

    private static int SelectPort(IPEndPoint[] endpoints)
        => endpoints.Length > 0 ? endpoints[0].Port : 443;

    private bool TryAcquire(IPAddress address)
    {
        lock (_perClientLock)
        {
            _perClient.TryGetValue(address, out var current);
            if (current >= _options.MaxConnectionsPerClient)
            {
                return false;
            }

            _perClient[address] = current + 1;
            return true;
        }
    }

    private void Release(IPAddress address)
    {
        lock (_perClientLock)
        {
            if (!_perClient.TryGetValue(address, out var current))
            {
                return;
            }

            if (current <= 1)
            {
                _perClient.Remove(address);
            }
            else
            {
                _perClient[address] = current - 1;
            }
        }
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

    public void Dispose()
    {
        _ = StopAsync();
        GC.SuppressFinalize(this);
    }
}
