using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Snipium.App.Services;

/// <summary>
/// One Snipium per user: a second launch hands its arguments to the running copy and exits.
/// That is how "snipium --capture region" (a desktop shortcut on Wayland, a script, a Stream
/// Deck button) reaches the tray app. Named pipes are Unix domain sockets on macOS and Linux.
/// </summary>
internal static class SingleInstance
{
    private static readonly string PipeName = "Snipium-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName)))[..16];

    /// <summary>True when a running copy took the arguments: this launch should exit.</summary>
    public static bool TryForward(IReadOnlyList<string> args)
    {
        try
        {
            var line = CommandLine.Parse(args);
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(TimeSpan.FromMilliseconds(300));
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
            foreach (var arg in line.ToArgs()) writer.WriteLine(arg);
            writer.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false; // Nobody listening: this is the first copy.
        }
    }

    /// <summary>Receives later launches' arguments for the life of the app, on a background thread.</summary>
    public static void Listen(Action<IReadOnlyList<string>> received)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    var args = new List<string>();
                    while (reader.ReadLine() is { } line)
                    {
                        if (line.Length > 0) args.Add(line);
                    }
                    received(args);
                }
                catch (IOException)
                {
                    Thread.Sleep(1000);
                }
            }
        })
        {
            IsBackground = true,
            Name = "Snipium single instance",
        };
        thread.Start();
    }
}
