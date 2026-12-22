using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace AiSniProxy.Core;

public static class DnsCache
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(5);

    private sealed record Entry(IPAddress[] Addresses, DateTime ExpiresAt);

    private static readonly ConcurrentDictionary<string, Entry> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static void Clear() => Cache.Clear();

    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return [literal];
        }

        if (Cache.TryGetValue(host, out var cached) && cached.ExpiresAt > DateTime.UtcNow)
        {
            return cached.Addresses;
        }

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        Cache[host] = new Entry(addresses, DateTime.UtcNow + DefaultTtl);
        return addresses;
    }

    public static async ValueTask<Socket> ConnectAsync(string host, int port, TimeSpan connectTimeout, CancellationToken cancellationToken = default)
    {
        var addresses = await ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        return await ConnectAsync(addresses, port, connectTimeout, cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<Socket> ConnectAsync(IPAddress[] addresses, int port, TimeSpan connectTimeout, CancellationToken cancellationToken = default)
    {
        Exception? lastError = null;
        foreach (var address in Order(addresses))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(connectTimeout);
            try
            {
                await socket.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);
                EnableKeepAlive(socket);
                return socket;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastError = ex;
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    private static System.Collections.Generic.IEnumerable<IPAddress> Order(IPAddress[] addresses)
        => addresses.Where(static a => a.AddressFamily == AddressFamily.InterNetwork)
            .Concat(addresses.Where(static a => a.AddressFamily == AddressFamily.InterNetworkV6));

    private static void EnableKeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 75);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 15);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 4);
        }
        catch (Exception)
        {
        }
    }
}
