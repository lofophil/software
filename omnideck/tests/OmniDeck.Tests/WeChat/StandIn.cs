using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.WeChat;

/// <summary>
/// Stands for WeChat: a program of its own with one or more windows that do what WeChat does, when a test tells them to. No test ever
/// touches a real WeChat. Started with OmniDeck.Tests.exe --standin [LEFT TOP WIDTH HEIGHT]; then it reads one command per line.
/// All sizes are those of the visible frame, in units of a screen with 100 %.
/// </summary>
internal static class StandInProgram
{
    public const string Command = "--standin";
    public static readonly Color Color = Color.FromRgb(46, 139, 87);

    /// <summary>The invisible border at the left and the right together, and below.</summary>
    private const int Sides = 14, Below = 7;

    public static int Run(string[] args)
    {
        var place = args.Length == 4 ? args.Select(a => int.Parse(a, CultureInfo.InvariantCulture)).ToArray() : [140, 120, 957, 648];
        var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
        var window = NewWindow(new PixelRect(place[0], place[1], place[2], place[3]));
        window.SourceInitialized += (_, _) =>
        {
            var reader = new Thread(() => Read(window)) { IsBackground = true };
            reader.Start();
        };
        window.Loaded += (_, _) => Say($"ready {Handle(window)}");
        return app.Run(window);
    }

    private static Window NewWindow(PixelRect at) => new()
    {
        Title = "替身窗口（不是微信）",
        ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = at.X - Sides / 2, Top = at.Y, Width = at.Width + Sides, Height = at.Height + Below,
        MinWidth = 486 + Sides, MinHeight = 445 + Below,
        Background = new SolidColorBrush(Color),
        Content = new TextBox { Width = 200, Height = 30, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 120, 0, 0) },
    };

    private static IntPtr Handle(Window window) => new WindowInteropHelper(window).Handle;

    private static void Say(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }

    private static void Read(Window window)
    {
        while (Console.In.ReadLine() is { } line)
        {
            var words = line.Split(' ');
            window.Dispatcher.Invoke(() => Do(window, words[0], [.. words.Skip(1).Select(w => int.Parse(w, CultureInfo.InvariantCulture))]));
            Say("done " + line);
        }
        window.Dispatcher.Invoke(Application.Current.Shutdown); // the test has ended
    }

    private static void Do(Window window, string command, int[] n)
    {
        switch (command)
        {
            case "width": // like opening the search
                window.Width = n[0] + Sides;
                break;
            case "minimum":
                (window.MinWidth, window.MinHeight) = (n[0] + Sides, n[1] + Below);
                break;
            case "hide": // like closing WeChat to the notification area
                window.Hide();
                break;
            case "show":
                window.Show();
                break;
            case "minimize":
                window.WindowState = WindowState.Minimized;
                break;
            case "restore":
                window.WindowState = WindowState.Normal;
                break;
            case "maximize":
                window.WindowState = WindowState.Maximized;
                break;
            case "close":
                window.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
                break;
            case "hang": // like a program that does not respond; the test does not wait for the end
                window.Dispatcher.BeginInvoke(() => Thread.Sleep(n[0]));
                break;
            case "second":
                NewWindow(new PixelRect(n[0], n[1], 700, 500)).Show();
                break;
            case "main": // closes the main window; the program goes on as long as it has another one
                window.Close();
                break;
            case "pull": // what Windows reports when the user pulls at the left (0) or the right (1) edge
                NotifyWinEvent(OtherWindow.DragStarted, Handle(window), 0, 0);
                if (n[0] == 0) window.Left -= n[1] - (window.Width - Sides);
                window.Width = n[1] + Sides;
                NotifyWinEvent(OtherWindow.DragEnded, Handle(window), 0, 0);
                break;
            case "move": // the same for the title bar
                NotifyWinEvent(OtherWindow.DragStarted, Handle(window), 0, 0);
                window.Left += n[0];
                window.Top += n[1];
                NotifyWinEvent(OtherWindow.DragEnded, Handle(window), 0, 0);
                break;
            default:
                throw new ArgumentException(command);
        }
    }

    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint what, IntPtr window, int item, int child);
}

/// <summary>A stand-in as a test sees it.</summary>
internal sealed class StandIn : IDisposable
{
    private readonly Process _process;

    private StandIn(Process process, IntPtr window) => (_process, Window) = (process, window);

    public IntPtr Window { get; }
    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;
    public PixelRect Frame => OtherWindow.Frame(Window);

    /// <summary>Docking finds only the stand-ins given here, until the next call. Without any it finds nothing at all.</summary>
    public static void Offer(params StandIn[] standIns) =>
        WeChatFinder.Processes = () => [.. standIns.Where(s => !s.HasExited).Select(s => (s.ProcessId, s._process.StartTime))];

    public static async Task<StandIn> StartAsync(params int[] place)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.Tests.exe"))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
        };
        foreach (var arg in new[] { StandInProgram.Command }.Concat(place.Select(p => p.ToString(CultureInfo.InvariantCulture)))) info.ArgumentList.Add(arg);
        var process = Process.Start(info)!;
        var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.IsNotNull(line, "the stand-in did not start");
        StringAssert.StartsWith(line, "ready ");
        return new StandIn(process, IntPtr.Parse(line[6..], CultureInfo.InvariantCulture));
    }

    /// <summary>Completes when the stand-in has done it.</summary>
    public async Task DoAsync(string command)
    {
        await _process.StandardInput.WriteLineAsync(command);
        await _process.StandardInput.FlushAsync();
        Assert.AreEqual("done " + command, await _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
    }

    /// <summary>Only the process started here is ended.</summary>
    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill();
        _process.WaitForExit();
        _process.Dispose();
        Offer();
    }
}
