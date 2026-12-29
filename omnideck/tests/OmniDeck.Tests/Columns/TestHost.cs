using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using OmniDeck.App.Shell;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

/// <summary>
/// Runs the app in a process of its own, so a test can really close and reopen it.
/// OmniDeck.Tests.exe --host FOLDER open [SITE]         the usual program on the data in FOLDER with local test pages, for testing by hand
/// OmniDeck.Tests.exe --host FOLDER long MINUTES        five columns for a long time, see Workspaces/LongRun.cs
/// OmniDeck.Tests.exe --host FOLDER login COLUMN NAME   signs in on the test page, then closes the window
/// OmniDeck.Tests.exe --host FOLDER state               writes each column's login to state.json, then closes
/// OmniDeck.Tests.exe --host FOLDER workspaces          changes a lot, then waits to be killed, see Workspaces/CrashHost.cs
/// OmniDeck.Tests.exe --host FOLDER dock PROCESS shown  docks the stand-in for WeChat, then waits to be killed, see WeChat/WeChatDockTests.cs
/// OmniDeck.Tests.exe --standin                         the stand-in itself, see WeChat/StandIn.cs
/// </summary>
internal static class TestHost
{
    [STAThread]
    public static int Main(string[] args)
    {
        WeChat.StandIn.Offer(); // never the real WeChat of this computer
        if (args is [WeChat.StandInProgram.Command, .. var place]) return WeChat.StandInProgram.Run(place);
        if (args is not ["--host", var folder, var command, ..])
        {
            Console.Error.WriteLine("This file is run by 'dotnet test'.");
            return 2;
        }
        if (command == "open") return Open(folder, args.ElementAtOrDefault(3));
        if (command == Workspaces.LongRun.Command) return Workspaces.LongRun.Run(folder, double.Parse(args[3], CultureInfo.InvariantCulture));
        try
        {
            Ui.Run(() => RunAsync(folder, command, args[3..])).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    /// <summary>Links and copied text really leave the app here, unlike in the automatic tests.</summary>
    private static int Open(string folder, string? site)
    {
        var paths = new DataPaths(folder);
        // Without this, the first start would open the five real platforms.
        if (!File.Exists(paths.Database)) TestApp.Seed(folder, ("a.omnideck.test", "账号 1", TestApp.A), ("b.omnideck.test", "账号 1", TestApp.B));
        return Program.Run(paths, services => TestApp.ServePages(services, site is null ? null : Path.GetFullPath(site)));
    }

    private static async Task RunAsync(string folder, string command, string[] rest)
    {
        var app = await TestApp.StartAsync(folder);
        if (command == Workspaces.CrashHost.Command) await Workspaces.CrashHost.RunAsync(app, folder);
        else if (command == WeChat.DockHost.Command) await WeChat.DockHost.RunAsync(app, folder, rest);
        else if (command == "login")
        {
            await app.Login(app.Deck.Views[int.Parse(rest[0])], rest[1]);
        }
        else
        {
            var state = new List<string>();
            foreach (var view in app.Deck.Views) state.Add(await app.Who(view));
            File.WriteAllText(Path.Combine(folder, "state.json"), JsonSerializer.Serialize(state));
        }
        await app.CloseAsync();
    }

    public static async Task StartAsync(string folder, params string[] command)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.Tests.exe"))
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "--host", folder }.Concat(command)) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = await process.StandardError.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(90));
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, errors);
    }

    public static async Task<string[]> StateAsync(string folder)
    {
        await StartAsync(folder, "state");
        return JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(folder, "state.json")))!;
    }
}
