using System;
using System.Diagnostics;
using System.IO;

namespace AiSniProxy.Core;

public static class DnsFlush
{
    public static bool Flush()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "ipconfig",
                    Arguments = "/flushdns",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                process?.WaitForExit(3000);
                return true;
            }

            if (File.Exists("/usr/bin/resolvectl"))
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "/usr/bin/resolvectl",
                    Arguments = "flush-caches",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                process?.WaitForExit(3000);
                return true;
            }

            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
