using System.Threading;

namespace AiSniProxy.Core;

public sealed class RelayCounters
{
    private long _bytesToClient;
    private long _bytesToUpstream;
    private long _connections;
    private long _activeConnections;
    private long _rejected;

    public long BytesToClient => Interlocked.Read(ref _bytesToClient);
    public long BytesToUpstream => Interlocked.Read(ref _bytesToUpstream);
    public long Connections => Interlocked.Read(ref _connections);
    public long ActiveConnections => Interlocked.Read(ref _activeConnections);
    public long Rejected => Interlocked.Read(ref _rejected);

    public void ConnectionOpened()
    {
        Interlocked.Increment(ref _connections);
        Interlocked.Increment(ref _activeConnections);
    }

    public void ConnectionClosed()
    {
        Interlocked.Decrement(ref _activeConnections);
    }

    public void RejectedConnection()
    {
        Interlocked.Increment(ref _rejected);
    }

    public void AddToClient(long value)
    {
        Interlocked.Add(ref _bytesToClient, value);
    }

    public void AddToUpstream(long value)
    {
        Interlocked.Add(ref _bytesToUpstream, value);
    }
}
