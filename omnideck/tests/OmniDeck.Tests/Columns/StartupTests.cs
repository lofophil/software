using System.Diagnostics;
using System.IO;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

/// <summary>Runs the real OmniDeck.exe as a portable copy with an empty workspace, so no web page is opened.</summary>
[TestClass]
public sealed class StartupTests
{
    public TestContext TestContext { get; set; } = null!;

    private static string PortableCopy()
    {
        var folder = TestApp.NewFolder();
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(AppContext.BaseDirectory, file);
            var needed = !relative.Contains('\\') || relative.StartsWith(@"runtimes\win-x64\");
            if (!needed) continue;
            var target = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        File.WriteAllText(Path.Combine(folder, DataPaths.PortableMarker), "");
        using var db = Database.Open(Path.Combine(folder, "Data", "omnideck.db"));
        new ColumnStore(db).AddWorkspace("空");
        return folder;
    }

    [TestMethod]
    public async Task Exe_StartsOnceAndClosesCleanly()
    {
        var folder = PortableCopy();
        var exe = Path.Combine(folder, "OmniDeck.exe");
        var clock = Stopwatch.StartNew();
        using var first = Process.Start(exe);
        try
        {
            while (first.MainWindowHandle == 0 && clock.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(20);
                first.Refresh();
                Assert.IsFalse(first.HasExited, "the program stopped during start");
            }
            first.WaitForInputIdle(5000);
            TestContext.WriteLine($"window after {clock.ElapsedMilliseconds} ms");
            Assert.AreEqual("空 — OmniDeck", first.MainWindowTitle);

            using var second = Process.Start(exe);
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(0, second.ExitCode);
            Assert.IsFalse(first.HasExited);

            Assert.IsTrue(first.CloseMainWindow());
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(0, first.ExitCode);
        }
        finally
        {
            if (!first.HasExited) first.Kill();
        }
        var log = Path.Combine(folder, "Data", "logs", "omnideck.log");
        Assert.IsFalse(File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "");
    }
}
