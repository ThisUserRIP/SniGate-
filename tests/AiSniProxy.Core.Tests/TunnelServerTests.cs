using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AiSniProxy.Core;
using Xunit;

namespace AiSniProxy.Core.Tests;

public sealed class EchoBackend : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _loop;
    private long _receivedBytes;

    public EchoBackend()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = AcceptLoopAsync();
    }

    public int Port { get; }

    public long ReceivedBytes => Interlocked.Read(ref _receivedBytes);

    private async Task AcceptLoopAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_lifetime.Token);
            }
            catch (Exception)
            {
                break;
            }

            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using var _ = client;
            client.Client.NoDelay = true;
            var buffer = new byte[65536];
            while (true)
            {
                var read = await client.Client.ReceiveAsync(buffer, SocketFlags.None, _lifetime.Token);
                if (read == 0)
                {
                    break;
                }

                Interlocked.Add(ref _receivedBytes, read);
                await client.Client.SendAsync(buffer.AsMemory(0, read), SocketFlags.None, _lifetime.Token);
            }
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _listener.Stop();
        try
        {
            _loop.Wait(1000);
        }
        catch (Exception)
        {
        }

        _lifetime.Dispose();
    }
}

public static class HelloBuilder
{
    public static byte[] Build(string host)
    {
        var name = Encoding.ASCII.GetBytes(host);
        var serverNameList = new byte[name.Length + 5];
        BinaryPrimitives.WriteUInt16BigEndian(serverNameList, (ushort)(name.Length + 3));
        serverNameList[2] = 0x00;
        BinaryPrimitives.WriteUInt16BigEndian(serverNameList.AsSpan(3), (ushort)name.Length);
        name.CopyTo(serverNameList, 5);

        var extensions = new byte[serverNameList.Length + 4];
        BinaryPrimitives.WriteUInt16BigEndian(extensions, 0x0000);
        BinaryPrimitives.WriteUInt16BigEndian(extensions.AsSpan(2), (ushort)serverNameList.Length);
        serverNameList.CopyTo(extensions, 4);

        using var body = new System.IO.MemoryStream();
        body.Write(new byte[] { 0x03, 0x03 });
        body.Write(new byte[32]);
        body.WriteByte(0x00);
        body.Write(new byte[] { 0x00, 0x02, 0x13, 0x01 });
        body.WriteByte(0x01);
        body.WriteByte(0x00);
        Span<byte> extensionsLength = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(extensionsLength, (ushort)extensions.Length);
        body.Write(extensionsLength);
        body.Write(extensions);

        var handshake = new byte[4 + body.Length];
        handshake[0] = 0x01;
        handshake[1] = (byte)((body.Length >> 16) & 0xFF);
        handshake[2] = (byte)((body.Length >> 8) & 0xFF);
        handshake[3] = (byte)(body.Length & 0xFF);
        body.Position = 0;
        body.Read(handshake, 4, (int)body.Length);

        var record = new byte[5 + handshake.Length];
        record[0] = 0x16;
        record[1] = 0x03;
        record[2] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(3), (ushort)handshake.Length);
        handshake.CopyTo(record, 5);
        return record;
    }
}

public class TunnelServerTests : IDisposable
{
    private readonly EchoBackend _backendA = new();
    private readonly EchoBackend _backendB = new();

    [Fact]
    public async Task Tunnel_RoutesBySniToMatchingBackend()
    {
        using var server = StartTunnel(AllowedList(), MakeResolver());

        var hello = HelloBuilder.Build("a.example");
        using var client = await ConnectAsync(server.ListenEndPoint!.Port);
        await client.Client.SendAsync(hello, SocketFlags.None);
        await DiscardAsync(client.Client, hello.Length);

        await client.Client.SendAsync("payload-for-a"u8.ToArray(), SocketFlags.None);
        Assert.Equal("payload-for-a", await ReceiveAllAsync(client.Client, "payload-for-a".Length));
        Assert.Equal(0, server.Counters.Rejected);
        Assert.Equal(0, _backendB.ReceivedBytes);
    }

    [Fact]
    public async Task Tunnel_RejectsNonListedSni()
    {
        using var server = StartTunnel(AllowedList(), MakeResolver());

        using var client = await ConnectAsync(server.ListenEndPoint!.Port);
        await client.Client.SendAsync(HelloBuilder.Build("unknown.example"), SocketFlags.None);

        Assert.True(await ReceiveEofAsync(client.Client));
        Assert.Equal(1, server.Counters.Rejected);
        Assert.Equal(0, _backendA.ReceivedBytes);
    }

    [Fact]
    public async Task Tunnel_RejectsNonTlsTraffic()
    {
        using var server = StartTunnel(AllowedList(), MakeResolver());

        using var client = await ConnectAsync(server.ListenEndPoint!.Port);
        await client.Client.SendAsync("GET / HTTP/1.1\r\n\r\n"u8.ToArray(), SocketFlags.None);

        Assert.True(await ReceiveEofAsync(client.Client));
        Assert.Equal(1, server.Counters.Rejected);
    }

    [Fact]
    public async Task Tunnel_ForwardsHelloAndPayloadIntact()
    {
        using var server = StartTunnel(AllowedList(), MakeResolver());

        var hello = HelloBuilder.Build("a.example");
        using var client = await ConnectAsync(server.ListenEndPoint!.Port);
        await client.Client.SendAsync(hello, SocketFlags.None);
        await client.Client.SendAsync("body-bytes"u8.ToArray(), SocketFlags.None);

        var expected = hello.Length + "body-bytes".Length;
        await WaitUntilAsync(() => _backendA.ReceivedBytes == expected, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Tunnel_AllowsEverythingWithoutWhitelist()
    {
        using var server = StartTunnel(null, MakeResolver());

        var hello = HelloBuilder.Build("b.example");
        using var client = await ConnectAsync(server.ListenEndPoint!.Port);
        await client.Client.SendAsync(hello, SocketFlags.None);
        await DiscardAsync(client.Client, hello.Length);

        await client.Client.SendAsync("any-host-ok"u8.ToArray(), SocketFlags.None);
        Assert.Equal("any-host-ok", await ReceiveAllAsync(client.Client, "any-host-ok".Length));
        Assert.Equal(0, server.Counters.Rejected);
    }

    [Fact]
    public async Task Tunnel_EnforcesPerClientLimit()
    {
        using var server = StartTunnel(AllowedList(), MakeResolver(), maxPerClient: 1);

        using var first = await ConnectAsync(server.ListenEndPoint!.Port);
        await Task.Delay(800);

        using var second = await ConnectAsync(server.ListenEndPoint.Port);
        await second.Client.SendAsync(HelloBuilder.Build("a.example"), SocketFlags.None);

        Assert.True(await ReceiveEofAsync(second.Client));
        Assert.Equal(1, server.Counters.Rejected);
    }

    [Fact]
    public async Task Tunnel_HandlesConcurrentConnections()
    {
        using var server = StartTunnel(AllowedList(), MakeResolver());

        const int parallel = 16;
        var hellos = new byte[parallel][];
        var clients = new TcpClient[parallel];
        for (var i = 0; i < parallel; i++)
        {
            hellos[i] = HelloBuilder.Build("a.example");
            clients[i] = await ConnectAsync(server.ListenEndPoint!.Port);
            await clients[i].Client.SendAsync(hellos[i], SocketFlags.None);
        }

        for (var i = 0; i < parallel; i++)
        {
            await DiscardAsync(clients[i].Client, hellos[i].Length);
        }

        for (var i = 0; i < parallel; i++)
        {
            var payload = $"message-{i}";
            await clients[i].Client.SendAsync(Encoding.ASCII.GetBytes(payload), SocketFlags.None);
            Assert.Equal(payload, await ReceiveAllAsync(clients[i].Client, payload.Length));
        }

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }

    private DomainList AllowedList() => DomainList.Parse(new[] { "a.example", "b.example" });

    private TunnelServer StartTunnel(DomainList? allowed, Func<string, CancellationToken, ValueTask<IPEndPoint[]>>? resolver, int maxPerClient = 100)
    {
        var server = new TunnelServer(new TunnelServerOptions
        {
            Allowed = allowed,
            EndpointResolver = resolver,
            MaxConnectionsPerClient = maxPerClient,
            HandshakeTimeoutMs = 10_000,
            ConnectTimeoutMs = 3_000,
        });
        server.Start(new IPEndPoint(IPAddress.Loopback, 0));
        return server;
    }

    private Func<string, CancellationToken, ValueTask<IPEndPoint[]>> MakeResolver()
    {
        ValueTask<IPEndPoint[]> Resolve(string host, CancellationToken cancellationToken)
        {
            var port = host switch
            {
                "a.example" => _backendA.Port,
                "b.example" => _backendB.Port,
                _ => throw new SocketException((int)SocketError.HostNotFound),
            };
            return ValueTask.FromResult(new[] { new IPEndPoint(IPAddress.Loopback, port) });
        }

        return Resolve;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("The condition was not met in time.");
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        client.Client.NoDelay = true;
        return client;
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
                throw new InvalidOperationException("The backend closed the connection unexpectedly.");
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

    private static async Task<bool> ReceiveEofAsync(Socket socket)
    {
        var buffer = new byte[64];
        try
        {
            var read = await socket.ReceiveAsync(buffer, SocketFlags.None);
            return read == 0;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
        {
            return true;
        }
    }

    public void Dispose()
    {
        _backendA.Dispose();
        _backendB.Dispose();
        DnsCache.Clear();
    }
}
