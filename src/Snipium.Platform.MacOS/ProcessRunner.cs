using System.Diagnostics;

namespace Snipium.Platform.MacOS;

/// <summary>
/// Runs the macOS command-line tools Snipium leans on (screencapture, open, afplay). Always
/// with UseShellExecute off and an argument list, so file names with spaces or quotes can't be
/// misread, and always with a timeout so a stuck tool can't hang a capture.
/// </summary>
internal static class ProcessRunner
{
    /// <summary>Runs the tool and returns its exit code; kills it and throws on timeout or
    /// cancellation.</summary>
    public static async Task<(int ExitCode, string Error)> RunAsync(
        string fileName, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var process = Start(fileName, arguments);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileName(fileName)} did not finish within {timeout.TotalSeconds:0} s.");
        }
        return (process.ExitCode, (await stderr.ConfigureAwait(false)).Trim());
    }

    /// <summary>Synchronous variant for interface members that aren't async.</summary>
    public static (int ExitCode, string Error) Run(string fileName, IEnumerable<string> arguments, TimeSpan timeout)
    {
        using var process = Start(fileName, arguments);
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            Kill(process);
            throw new TimeoutException($"{Path.GetFileName(fileName)} did not finish within {timeout.TotalSeconds:0} s.");
        }
        process.WaitForExit(); // flushes the redirected stream
        return (process.ExitCode, stderr.Result.Trim());
    }

    /// <summary>Starts the tool and forgets it, apart from killing it after the timeout so it
    /// can't linger. Errors are swallowed: used for sounds and Finder, where failing quietly is
    /// the right outcome.</summary>
    public static void FireAndForget(string fileName, IEnumerable<string> arguments, TimeSpan timeout)
    {
        var args = arguments.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(fileName, args, timeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        });
    }

    private static Process Start(string fileName, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException($"Could not start {fileName}.");
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }
}
