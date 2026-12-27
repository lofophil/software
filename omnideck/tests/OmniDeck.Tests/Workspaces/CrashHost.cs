using System.Diagnostics;
using System.IO;
using OmniDeck.App.Columns;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Workspaces;

/// <summary>
/// Runs the app in a process of its own, changes everything AC5 asks to be kept, and waits. The test then
/// ends that process by force, so nothing can be saved on the way out.
/// </summary>
internal static class CrashHost
{
    public const string Command = "workspaces";
    private const string ReadyFile = "ready.txt";

    public static readonly PixelRect FirstBounds = new(60, 40, 1100, 700);
    public static readonly PixelRect SecondBounds = new(140, 90, 900, 640);

    /// <summary>The first window ends on "测试" with the main layout, a second window on "影像" with the grid.</summary>
    public static async Task RunAsync(TestApp app, string folder)
    {
        var manager = WorkspaceManager.Of(app.Services);
        var deck = app.Deck;
        deck.SetWidth(deck.Views[0], 520);
        deck.Views[1].SetZoom(0.8);
        deck.Move(deck.Views[2], 0);
        deck.SetLayout(LayoutKind.Main);
        deck.SetMainRatio(0.6);
        deck.SetSplit(new DeckSplit(0.7, 0.4));
        deck.SetCurrent(deck.Views[1]);

        var second = manager.Store.Create("影像");
        var window = await manager.OpenInNewWindowAsync(second, app.Window);
        await window.Deck.AddAsync(deck.Views[0].Account, new Uri(TestApp.B));
        window.Deck.SetLayout(LayoutKind.Grid);
        window.Deck.SetSplit(new DeckSplit(0.3, 0.6));

        Native.Move(app.Window, FirstBounds);
        Native.Move(window, SecondBounds);
        await Task.Delay(1000); // the design allows 500 ms until a change is saved
        File.WriteAllText(Path.Combine(folder, ReadyFile), "");
        await Task.Delay(Timeout.Infinite);
    }

    public static async Task RunAndKillAsync(string folder)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.Tests.exe"), ["--host", folder, Command])
        {
            UseShellExecute = false,
        };
        using var process = Process.Start(info)!;
        try
        {
            await Ui.Until(() => process.HasExited || File.Exists(Path.Combine(folder, ReadyFile)), "changes in the other process", 60);
            Assert.IsFalse(process.HasExited, "the other process stopped by itself");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true); // only the process started above and its browser
            await process.WaitForExitAsync();
        }
    }
}
