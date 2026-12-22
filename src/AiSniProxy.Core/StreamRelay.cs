using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace AiSniProxy.Core;

public static class StreamRelay
{
    public const int BufferSize = 65536;

    public static async Task RelayAsync(Socket left, Socket right, RelayCounters? counters = null, CancellationToken cancellationToken = default)
    {
        var toRight = PumpAsync(left, right, counters is null ? null : counters.AddToUpstream, cancellationToken);
        var toLeft = PumpAsync(right, left, counters is null ? null : counters.AddToClient, cancellationToken);
        await Task.WhenAll(toRight, toLeft).ConfigureAwait(false);
    }

    private static async Task PumpAsync(Socket from, Socket to, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (true)
            {
                var read = await from.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await to.SendAsync(buffer.AsMemory(0, read), SocketFlags.None, cancellationToken).ConfigureAwait(false);
                onBytes?.Invoke(read);
            }

            TryShutdownSend(to);
        }
        catch (Exception)
        {
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void TryShutdownSend(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception)
        {
        }
    }
}
