using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace UxtuMini.Platform;

internal sealed record ResetServices(Func<Window, bool> Confirm, Func<Task> RequestRestart)
{
    internal static ResetServices Windows { get; } = new(ResetDialog.Confirm, RestartWindowsAsync);
    internal static ResetServices Simulated { get; } = new(_ => true, () => Task.CompletedTask);

    // Keep /t at zero. A positive timeout implies forced closure of applications.
    // Use the system executable directly, with no shell or user-supplied arguments.
    internal static ProcessStartInfo RestartCommand() => new(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
    {
        WorkingDirectory = Environment.SystemDirectory,
        UseShellExecute = false,
        CreateNoWindow = true,
        ArgumentList = { "/r", "/t", "0" }
    };

    private static async Task RestartWindowsAsync()
    {
        using var request = Process.Start(RestartCommand()) ??
            throw new InvalidOperationException("Windows could not start the restart request.");
        await request.WaitForExitAsync();
        if (request.ExitCode != 0)
            throw new InvalidOperationException($"Windows declined the restart (code {request.ExitCode}).");
    }
}
