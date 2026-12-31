using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace Tailspen.App;

internal static class Log
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "tailspen");

    public static void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Ends tailspen if its interface hangs, because a hung window over the whole screen would lock the user
/// out. Ending the process removes its windows.
/// </summary>
internal static class Watchdog
{
    private const int AllowedMisses = 5; // seconds
    private static volatile bool _stopped;

    /// <summary>For the last message before closing: Windows may show it without letting our interface run.</summary>
    public static void Stop() => _stopped = true;

    public static void Start(Dispatcher dispatcher)
    {
        int misses = 0;
        var thread = new Thread(() =>
        {
            // Counts checks, not clock time, so waking from sleep does not look like a hang.
            while (!_stopped)
            {
                Thread.Sleep(1000);
                if (_stopped) return;
                if (Interlocked.Increment(ref misses) > AllowedMisses)
                {
                    Log.Write("The interface stopped responding. Closing.");
                    Process.GetCurrentProcess().Kill();
                }
                dispatcher.BeginInvoke(DispatcherPriority.Send, () => Interlocked.Exchange(ref misses, 0));
            }
        }) { IsBackground = true, Name = "Watchdog" };
        thread.Start();
    }
}
