using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OmniPilot.Mocks;

namespace OmniPilot.Assist.Tests;

/// <summary>
/// 模拟 Codex 的实时语音接口。其他请求原样转给共用的 OmniPilot.Mocks.exe；thread/realtime/* 在这里回答。
/// 测试把要发出的通知一行一个写到 Notes 文件，收到的请求记录在 Log 文件。
/// </summary>
internal static class RealtimeProxy
{
    public const string Notes = "OMNIPILOT_RT_NOTES", LogName = "OMNIPILOT_RT_LOG";
    public static string Exe => Path.Combine(AppContext.BaseDirectory, "OmniPilot.Assist.Tests.exe");

    private static readonly object Lock = new();

    private static int Main(string[] args)
    {
        if (!args.Contains("app-server")) return 2;
        var utf8 = new UTF8Encoding(false);
        Console.InputEncoding = Console.OutputEncoding = utf8;
        string notes = Environment.GetEnvironmentVariable(Notes)!, log = Environment.GetEnvironmentVariable(LogName)!;
        var si = new ProcessStartInfo(MockProgram.Exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
        foreach (var a in args) si.ArgumentList.Add(a);
        using var p = Process.Start(si)!;
        new Thread(() => { while (p.StandardOutput.ReadLine() is { } l) Send(l); }) { IsBackground = true }.Start();
        string thread = "";
        new Thread(() =>
        {
            int sent = 0;
            while (true)
            {
                Thread.Sleep(20);
                if (thread.Length == 0 || !File.Exists(notes)) continue;
                using var f = new FileStream(notes, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var lines = new StreamReader(f).ReadToEnd().Split('\n');
                for (; sent < lines.Length - 1; sent++) Send(lines[sent].Replace("{thread}", thread));
            }
        }) { IsBackground = true }.Start();
        while (Console.In.ReadLine() is { } line)
        {
            var m = JsonNode.Parse(line)!;
            var method = (string?)m["method"] ?? "";
            if (!method.StartsWith("thread/realtime/")) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); continue; }
            File.AppendAllText(log, line + "\n", utf8);
            Send(new JsonObject { ["id"] = m["id"]!.DeepClone(), ["result"] = new JsonObject() }.ToJsonString());
            if (method == "thread/realtime/start") thread = (string)m["params"]!["threadId"]!;
            if (method == "thread/realtime/stop") thread = "";
        }
        p.StandardInput.Close();
        p.WaitForExit(3000);
        return 0;
    }

    private static void Send(string line) { lock (Lock) { Console.Out.Write(line + "\n"); Console.Out.Flush(); } }

    public static string Note(string method, object p) => JsonSerializer.Serialize(new { method, @params = p });
}
