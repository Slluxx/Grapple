using System.ComponentModel;
using System.Diagnostics;
using Grapple.Core;

namespace Grapple.Services;

public static class Elevated
{
    /// <summary>Run this same exe with a UAC prompt and wait for it.</summary>
    public static int Run(string arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = Paths.Executable,
            Arguments = arguments,
            WorkingDirectory = Path.GetDirectoryName(Paths.Executable) ?? Paths.DataDir,
            UseShellExecute = true,
            Verb = "runas",
        };

        try
        {
            using var process = Process.Start(info)
                                ?? throw new InvalidOperationException("Windows did not start the elevated helper.");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator permission was cancelled.");
        }
    }
}
