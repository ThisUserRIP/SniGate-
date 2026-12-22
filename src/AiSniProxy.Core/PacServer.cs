using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AiSniProxy.Core;

public sealed record PacServerOptions
{
    public IPEndPoint Listen { get; init; } = new(IPAddress.Loopback, 8090);
    public required Func<string> PacContent { get; init; }
}

public sealed class PacServer : IDisposable
{
    private readonly PacServerOptions _options;
    private TcpListener? _listener;
    private CancellationTokenSource? _lifetime;
    private Task? _acceptLoop;

    public PacServer(PacServerOptions options)
    {
        _options = options;
    }

    public bool IsRunning => _listener is not null;

    public IPEndPoint? ListenEndPoint { get; private set; }

    public void Start()
    {
        if (_listener is not null)
        {
            throw new InvalidOperationException("The PAC server is already running.");
        }

        _lifetime = new CancellationTokenSource();
        _listener = new TcpListener(_options.Listen);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start(64);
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

            _ = ServeAsync(client, cancellationToken);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using var _ = client;
            client.Client.NoDelay = true;
            var buffer = new byte[2048];
            var read = await client.Client.ReceiveAsync(buffer, SocketFlags.None, cancellationToken).ConfigureAwait(false);
            var request = Encoding.ASCII.GetString(buffer, 0, read);
            if (!request.StartsWith("GET /proxy.pac", StringComparison.Ordinal))
            {
                return;
            }

            var body = Encoding.UTF8.GetBytes(_options.PacContent());
            var head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nContent-Length: " +
                body.Length + "\r\nConnection: close\r\n\r\n");
            await client.Client.SendAsync(head, SocketFlags.None, cancellationToken).ConfigureAwait(false);
            await client.Client.SendAsync(body, SocketFlags.None, cancellationToken).ConfigureAwait(false);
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
