using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using EddaMarkdown.Core;

namespace EddaMarkdown;

/// <summary>Hands the paths that a second start of the app should open to the one that is running.</summary>
internal static class SingleInstance
{
    private const uint AnyProcess = uint.MaxValue;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Returns whether this is the first instance. If so, it receives the paths of later ones. If not, the
    /// first instance has the paths now.
    /// </summary>
    /// <param name="settingsPath">Apps with other settings are independent.</param>
    /// <param name="paths">What this instance should open.</param>
    /// <param name="dispatcher">Where to call <paramref name="received"/>, and where errors go.</param>
    /// <param name="received">Called with the paths of a later instance.</param>
    public static bool Start(
        string settingsPath, IReadOnlyList<string> paths, Dispatcher dispatcher, Action<string[]> received)
    {
        var name = "EddaMarkdown " + settingsPath.ToLowerInvariant().Replace('\\', '/');
        NamedPipeServerStream server;
        try
        {
            server = new(name, PipeDirection.In, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
        catch (IOException)
        {
            // The pipe exists, so another instance is running.
            Send(name, paths);
            return false;
        }
        Receive(server, opened => dispatcher.BeginInvoke(() => received(opened))).ContinueWith(
            failed => dispatcher.BeginInvoke(() => failed.GetAwaiter().GetResult()), TaskScheduler.Default);
        return true;
    }

    private static void Send(string name, IReadOnlyList<string> paths)
    {
        // A name that cannot be sent has to fail here. Half a message would look like another name.
        var message = EddaCore.StrictUtf8.GetBytes(string.Join("\n", paths));
        // Windows lets only the program that the user just started bring a window to the front.
        AllowSetForegroundWindow(AnyProcess);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.Out);
        client.Connect((int)Patience.TotalMilliseconds);
        client.Write(message, 0, message.Length);
    }

    private static async Task Receive(NamedPipeServerStream server, Action<string[]> received)
    {
        while (true)
        {
            await server.WaitForConnectionAsync().ConfigureAwait(false);
            // The stream has to stay open for the next instance.
            using (var reader = new StreamReader(server, Encoding.UTF8, false, bufferSize: 1024, leaveOpen: true))
            {
                var text = await reader.ReadToEndAsync().ConfigureAwait(false);
                received(text.Split(['\n'], StringSplitOptions.RemoveEmptyEntries));
            }
            server.Disconnect();
        }
    }

    [DllImport("user32", ExactSpelling = true)]
    private static extern bool AllowSetForegroundWindow(uint process);
}
