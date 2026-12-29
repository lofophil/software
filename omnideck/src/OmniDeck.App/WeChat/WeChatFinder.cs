using System.ComponentModel;
using System.Diagnostics;

namespace OmniDeck.App.WeChat;

/// <summary>A window of WeChat that could be docked.</summary>
/// <param name="Started">When its process was started. Windows gives the numbers of windows and processes out again.</param>
internal sealed record WeChatWindow(IntPtr Handle, int ProcessId, DateTime Started);

/// <summary>
/// Finds the main windows of the WeChat programs that are running. It never starts one. Windows are told apart by their kind and size
/// only; their titles are not read.
/// </summary>
internal static class WeChatFinder
{
    public const string ProcessName = "Weixin";

    /// <summary>The window for signing in is smaller. In units of a screen with 100 %.</summary>
    private const int SmallestSide = 340;

    /// <summary>The processes to look at. Tests put their stand-in here, so that they never touch a real WeChat.</summary>
    internal static Func<IReadOnlyList<(int Id, DateTime Started)>> Processes { get; set; } = RunningWeChat;

    /// <summary>In the order in which they were started.</summary>
    public static IReadOnlyList<WeChatWindow> Find()
    {
        var processes = Processes().ToDictionary(p => p.Id, p => p.Started);
        if (processes.Count == 0) return [];
        return [.. OtherWindow.All()
            .Select(w => (Window: w, Process: OtherWindow.ProcessOf(w)))
            .Where(w => processes.ContainsKey(w.Process) && IsMain(w.Window))
            .Select(w => new WeChatWindow(w.Window, w.Process, processes[w.Process]))
            .OrderBy(w => w.Started).ThenBy(w => w.Handle)];
    }

    /// <summary>Null when the process has ended or its number belongs to another program now.</summary>
    public static DateTime? StartOf(int process) => Processes().Where(p => p.Id == process).Select(p => (DateTime?)p.Started).FirstOrDefault();

    private static bool IsMain(IntPtr window)
    {
        if (!OtherWindow.IsShown(window) || !OtherWindow.IsMainKind(window)) return false;
        var size = OtherWindow.IsMinimized(window) ? OtherWindow.PlaceOf(window, 0, 0).Normal : OtherWindow.Bounds(window);
        var smallest = SmallestSide * OtherWindow.DpiOf(window) / 96;
        return size.Width >= smallest && size.Height >= smallest;
    }

    private static List<(int, DateTime)> RunningWeChat()
    {
        var found = new List<(int, DateTime)>();
        foreach (var process in Process.GetProcessesByName(ProcessName))
        {
            using (process)
            {
                try
                {
                    found.Add((process.Id, process.StartTime));
                }
                catch (InvalidOperationException)
                {
                    // It has ended just now.
                }
                catch (Win32Exception)
                {
                    found.Add((process.Id, default)); // runs as administrator; docking it will say so
                }
            }
        }
        return found;
    }
}
