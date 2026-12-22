using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AiSniProxy.Core;

namespace AiSniProxy.Relay;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var port = 443;
        string? allowedFile = null;
        var maxPerClient = 100;

        for (var i = 0; i < args.Length - 1; i += 2)
        {
            switch (args[i])
            {
                case "--port":
                    if (!int.TryParse(args[i + 1], out port) || port is < 1 or > 65535)
                    {
                        Console.WriteLine("error: --port must be a number between 1 and 65535");
                        return 2;
                    }

                    break;
                case "--allowed":
                    allowedFile = args[i + 1];
                    break;
                case "--max-per-client":
                    if (!int.TryParse(args[i + 1], out maxPerClient) || maxPerClient < 1)
                    {
                        Console.WriteLine("error: --max-per-client must be a positive number");
                        return 2;
                    }

                    break;
            }
        }

        if (allowedFile is null)
        {
            Console.WriteLine("snigate relay: TLS SNI router, beta");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  AiSniProxy.Relay --allowed <file> [--port 443] [--max-per-client 100]");
            Console.WriteLine();
            Console.WriteLine("The allowed file lists one host name per line; blank lines and #comments");
            Console.WriteLine("are ignored. Names with a leading dot cover all their subdomains.");
            Console.WriteLine();
            Console.WriteLine("Starting without a whitelist is refused on purpose: a relay that forwards");
            Console.WriteLine("every name it receives becomes an open relay within days.");
            return 2;
        }

        if (!File.Exists(allowedFile))
        {
            Console.WriteLine($"error: no allowed list at {allowedFile}");
            return 2;
        }

        var list = DomainList.Parse(File.ReadAllLines(allowedFile));
        if (!list.IsValid)
        {
            Console.WriteLine($"error: the allowed list is too short ({list.Count} names). Refusing to start.");
            return 3;
        }

        var server = new TunnelServer(new TunnelServerOptions
        {
            Allowed = list,
            UpstreamPort = 443,
            MaxConnectionsPerClient = maxPerClient,
        });

        server.Log += message => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");

        try
        {
            server.Start(new IPEndPoint(IPAddress.Any, port));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"error: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"snigate relay: listening on :{port}");
        Console.WriteLine($"allowed names: {list.Count}, per-client limit: {maxPerClient}");
        Console.WriteLine("press Ctrl+C to stop");

        var stopped = new TaskCompletionSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stopped.TrySetResult();
        };

        await stopped.Task.ConfigureAwait(false);
        await server.StopAsync().ConfigureAwait(false);
        Console.WriteLine("stopped");
        return 0;
    }
}
