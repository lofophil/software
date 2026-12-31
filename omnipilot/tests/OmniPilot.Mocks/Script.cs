using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace OmniPilot.Mocks;

/// <summary>模型的一个动作。用 Step 的静态方法创建。</summary>
public sealed record MockStep(string Kind)
{
    public string Text { get; init; } = "";
    public JsonElement? Args { get; init; }
    public int Number { get; init; }
}

/// <summary>按顺序写出模拟模型的行为，Codex、Claude Code 和 API 通用。</summary>
public static class Step
{
    public static MockStep Say(string text) => new("say") { Text = text };
    /// <summary>请求一个工具。同一批中的调用不等前一个的结果就发出。</summary>
    public static MockStep Call(string tool, object args) => new("call") { Text = tool, Args = JsonSerializer.SerializeToElement(args) };
    /// <summary>Claude Code：请求晚一些才送到，后面的会先到。</summary>
    public static MockStep Late(MockStep call, int ms) => call with { Number = ms };
    public static MockStep Wait(int ms) => new("wait") { Number = ms };
    /// <summary>模型的一次回复到此结束，等全部工具返回后再继续。API 会在这里结束响应，等下一次请求。</summary>
    public static MockStep EndBatch => new("end");
    /// <summary>Codex：codexErrorInfo 名称；Claude Code：assistant.error；API：错误代码。number 为 HTTP 状态。</summary>
    public static MockStep Fail(string error, int number = 0, string message = "模拟错误") => new("fail") { Text = error, Number = number, Args = JsonSerializer.SerializeToElement(message) };
    /// <summary>进程退出；API 为中途断开。</summary>
    public static MockStep Exit => new("exit");
    public static MockStep Garbage => new("garbage");
    /// <summary>Codex 向客户端发出的其他请求，例如 item/commandExecution/requestApproval。</summary>
    public static MockStep Request(string method, object args) => new("request") { Text = method, Args = JsonSerializer.SerializeToElement(args) };
    /// <summary>通知新的已用百分比（5 小时和每周）。</summary>
    public static MockStep Limits(int five, int week) => new("limits") { Number = five * 1000 + week };
    /// <summary>Codex：用自带的网页搜索，返回这些网页；open 为打开过的网页。没有允许搜索的会话会失败。</summary>
    public static MockStep Search(string query, (string Title, string Url)[] pages, string open = "") =>
        new("search") { Text = query, Args = JsonSerializer.SerializeToElement(new { open, results = pages.Select(p => new { type = "text_result", title = p.Title, url = p.Url, snippet = "摘要" }) }) };
    /// <summary>Codex：给用户的提醒。</summary>
    public static MockStep Warning(string text) => new("warning") { Text = text };
    /// <summary>一直不回答，直到被打断。</summary>
    public static MockStep Hang => new("hang");
    /// <summary>API 响应中报告的用量，放在这一批的任意位置。</summary>
    public static MockStep Usage(int input, int output) => new("usage") { Text = output.ToString(), Number = input };
}

/// <summary>
/// 脚本写好时还不知道观察编号和控件编号。参数中整个值是 "{obs}" 时，换成最近一次看到的观察编号；
/// 是 "{node:Button “点击我”}" 时，换成那次列出的第一个以这段文字开头的控件的编号。
/// </summary>
public sealed class MockRefs
{
    private readonly object _lock = new();
    private long _observation;
    private string _lines = "";

    /// <summary>记下一个工具结果；不是观察结果时忽略。</summary>
    public void See(string result)
    {
        if (!result.Contains("\"observation\"", StringComparison.Ordinal)) return;
        try
        {
            var data = JsonDocument.Parse(result).RootElement.GetProperty("data");
            if (!data.TryGetProperty("observation", out var o) || !data.TryGetProperty("untrusted_data", out var u)) return;
            lock (_lock) (_observation, _lines) = (o.GetInt64(), u.ToString());
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { } // 不是工具结果
    }

    /// <summary>从 API 请求的正文中找最近的观察结果。</summary>
    public void SeeAll(string body)
    {
        if (!body.Contains("observation", StringComparison.Ordinal)) return;
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.String && e.GetString() is { } s && s.StartsWith('{')) See(s);
            else if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Walk(p.Value);
            else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Walk(x);
        }
        try { Walk(JsonDocument.Parse(body).RootElement); } catch (JsonException) { } // 由调用方报告
    }

    public MockStep Fill(MockStep s, Action<string>? wrong = null)
    {
        if (s.Kind != "call" || s.Args is not { } args || !args.GetRawText().Contains('{', StringComparison.Ordinal)) return s;
        JsonNode? Change(JsonNode? n)
        {
            if (n is JsonObject o) return new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Change(p.Value))));
            if (n is JsonArray a) return new JsonArray([.. a.Select(Change)]);
            if (n is JsonValue v && v.TryGetValue(out string? t))
            {
                lock (_lock)
                {
                    if (t == "{obs}") return _observation;
                    if (t.StartsWith("{node:", StringComparison.Ordinal) && t.EndsWith('}'))
                    {
                        var m = Regex.Match(_lines, @"\[(\d+)\] " + Regex.Escape(t[6..^1]));
                        if (m.Success) return int.Parse(m.Groups[1].Value);
                        wrong?.Invoke("没有找到控件 " + t);
                        return -1;
                    }
                }
            }
            return n?.DeepClone();
        }
        return s with { Args = JsonSerializer.SerializeToElement(Change(JsonNode.Parse(args.GetRawText()))) };
    }
}

/// <summary>写到文件中，由模拟程序读取；每次请求都重新读取，测试可以中途修改。</summary>
public sealed record MockScript
{
    public const string FileVariable = "OMNIPILOT_MOCK_SCRIPT", LogVariable = "OMNIPILOT_MOCK_LOG";

    /// <summary>chatgpt、apiKey 或 none。</summary>
    public string Login { get; init; } = "chatgpt";
    /// <summary>登录的账号和套餐。和真实程序一样，进程只在启动时读取登录，之后换了账号要重新启动才知道。</summary>
    public string Email { get; init; } = "example@example.com";
    public string Plan { get; init; } = "plus";
    /// <summary>不为空时，读取额度返回这个错误。</summary>
    public string LimitsError { get; init; } = "";
    /// <summary>读取额度时一直不回答，例如网络连不上；其他请求照常。</summary>
    public bool LimitsSilent { get; init; }
    public int FiveUsed { get; init; } = 10;
    public int WeekUsed { get; init; } = 20;
    /// <summary>unix 秒。</summary>
    public long FiveResets { get; init; }
    public long WeekResets { get; init; }
    /// <summary>对应 rateLimitReachedType 和 ordinaryUsageAllowed=false。</summary>
    public bool Reached { get; init; }
    /// <summary>对 isolatedDynamicTools 的反应：yes 接受，refuse 报错，old 为不认识这个字段的旧版本。</summary>
    public string Isolated { get; init; } = "yes";
    /// <summary>Codex 的模型能不能看图片。</summary>
    public bool Vision { get; init; } = true;
    /// <summary>模拟旧版本缺少的方法。</summary>
    public string[] Missing { get; init; } = [];
    /// <summary>缺少 Code Mode 组件的那几份程序，写所在文件夹的名称；When 为 warning（建立会话时提醒）、stderr（只写在错误输出）或 turn（开始回答后才提醒）。</summary>
    public string[] NoTools { get; init; } = [];
    public string NoToolsWhen { get; init; } = "warning";
    /// <summary>只有这几份程序缺少 Missing 中的方法；空白表示都缺少。</summary>
    public string[] MissingIn { get; init; } = [];
    /// <summary>第 n 次提问的行为；超出时回答“好的”。</summary>
    public MockStep[][] Turns { get; init; } = [];

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public void Save(string file)
    {
        // 模拟程序可能正在读，先写到旁边再替换
        var temp = file + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        for (int i = 0; ; i++)
            try { File.Move(temp, file, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(20); }
    }

    public static MockScript Load(string file)
    {
        for (int i = 0; ; i++)
            try { return JsonSerializer.Deserialize<MockScript>(File.ReadAllText(file), Json)!; }
            catch (IOException) when (i < 20) { Thread.Sleep(20); }
    }
}

/// <summary>模拟程序和它的记录。每行一条：turn、call、result、interrupt、start 等。</summary>
public sealed class MockProgram
{
    private readonly string _script, _log;
    public static string Exe => Path.Combine(AppContext.BaseDirectory, "OmniPilot.Mocks.exe");
    public IReadOnlyDictionary<string, string?> Env { get; }

    public MockProgram(string dir, string name, MockScript? script = null)
    {
        Directory.CreateDirectory(dir);
        (_script, _log) = (Path.Combine(dir, name + ".json"), Path.Combine(dir, name + ".log"));
        Set(script ?? new());
        Env = new Dictionary<string, string?> { [MockScript.FileVariable] = _script, [MockScript.LogVariable] = _log };
    }

    public void Set(MockScript s) => s.Save(_script);

    /// <summary>在这个文件夹放一份模拟程序，用来模拟安装了几份的情况。</summary>
    public static string Install(string dir, string file)
    {
        Directory.CreateDirectory(dir);
        foreach (var ext in new[] { ".dll", ".deps.json", ".runtimeconfig.json" }) File.Copy(Path.ChangeExtension(Exe, ext), Path.Combine(dir, "OmniPilot.Mocks" + ext), true);
        var exe = Path.Combine(dir, file);
        File.Copy(Exe, exe, true);
        return exe;
    }

    /// <summary>
    /// 只有一个文件、复制到哪里都能运行的模拟程序，和真实的 codex.exe 一样。做法是改 .NET 启动程序中写的 dll 位置：
    /// 它只接受相对路径，所以先退到盘的最上层，再写完整的位置。要和原来的模拟程序在同一个盘。
    /// </summary>
    public static string InstallAlone(string dir, string file)
    {
        var bytes = File.ReadAllBytes(Exe);
        var name = System.Text.Encoding.UTF8.GetBytes("OmniPilot.Mocks.dll\0");
        var full = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(@"..\", 40)) + Path.ChangeExtension(Exe, ".dll")[Path.GetPathRoot(Exe)!.Length..] + "\0");
        int at = bytes.AsSpan().IndexOf(name);
        // 这里预留了 1024 字节，后面都是 0
        if (at < 0 || full.Length > 1000 || bytes.AsSpan(at + name.Length, full.Length).ContainsAnyExcept((byte)0)) throw new InvalidOperationException("启动程序的格式变了");
        full.CopyTo(bytes, at);
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, file);
        File.WriteAllBytes(exe, bytes);
        return exe;
    }

    public IReadOnlyList<string> Log
    {
        get
        {
            if (!File.Exists(_log)) return [];
            using var f = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new StreamReader(f).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
    }

    public int Count(string prefix) => Log.Count(l => l.StartsWith(prefix, StringComparison.Ordinal));
    /// <summary>发出的模型请求数。</summary>
    public int Turns => Count("turn ");
}
