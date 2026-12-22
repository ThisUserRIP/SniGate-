using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AiSniProxy.App.Services;

public static class Elevation
{
    [DllImport("libc", SetLastError = false)]
    private static extern uint geteuid();

    public static bool IsWindows => OperatingSystem.IsWindows();

    public static bool IsElevated
    {
        get
        {
            try
            {
                if (IsWindows)
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }

                return geteuid() == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static bool CanWriteHosts(string hostsPath)
    {
        try
        {
            using var stream = System.IO.File.Open(hostsPath, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static System.Threading.Tasks.Task<int> RunElevatedAsync(string executable, string arguments)
    {
        var completion = new System.Threading.Tasks.TaskCompletionSource<int>();
        try
        {
            var startInfo = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = true,
            };
            if (IsWindows)
            {
                startInfo.Verb = "runas";
            }

            var process = Process.Start(startInfo);
            if (process is null)
            {
                completion.SetResult(-1);
                return completion.Task;
            }

            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                try
                {
                    completion.SetResult(process.ExitCode);
                }
                catch (Exception)
                {
                    completion.SetResult(-1);
                }
            };
        }
        catch (Exception)
        {
            completion.SetResult(-1);
        }

        return completion.Task;
    }
}
