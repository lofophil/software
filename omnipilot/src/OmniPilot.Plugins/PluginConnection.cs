using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Plugins;

/// <summary>
/// 和一个插件的连接。本机插件放进和 codex 相同的 Job Object，软件退出或被强制结束时由系统一起结束。
/// 不提供 sampling、elicitation 和 roots，插件不能反过来使用模型或读取文件夹。
/// </summary>
internal sealed class PluginConnection : IAsyncDisposable
{
    private const int MaxText = 60_000;
    private readonly McpClient _client;
    private readonly Process? _process;

    private PluginConnection(McpClient client, Process? process) => (_client, _process) = (client, process);

    public string Version => _client.ServerInfo?.Version ?? "";
    /// <summary>连接断开时完成，包括插件自己退出。</summary>
    public Task Closed => _client.Completion;
    internal int ProcessId => _process?.Id ?? 0;

    public static async Task<PluginConnection> OpenAsync(PluginSource s, string workDir, HttpClient http, ITextCatalog text, Action toolsChanged, CancellationToken ct)
    {
        Process? p = null;
        try
        {
            IClientTransport transport;
            if (s.Transport == PluginTransport.Http)
            {
                transport = new HttpClientTransport(new() { Endpoint = new(s.Target.Trim()), Name = s.Name, ConnectionTimeout = TimeSpan.FromSeconds(20) }, http, null, false);
            }
            else
            {
                var (exe, args) = PluginPackage.Resolve(s.Target, text);
                Directory.CreateDirectory(workDir);
                p = ChildProcess.Start(exe, args, workDir);
                int lines = 0;
                // 必须一直读取，否则插件写满缓冲区后会卡住；日志只留前 40 行
                p.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } l && Interlocked.Increment(ref lines) <= 40) CoreLog.Info($"插件 {s.Name}：{(l.Length > 300 ? l[..300] : l)}"); };
                p.BeginErrorReadLine();
                transport = new StreamClientTransport(p.StandardInput.BaseStream, p.StandardOutput.BaseStream);
            }
            var options = new McpClientOptions
            {
                ClientInfo = new() { Name = "OmniPilot", Version = typeof(PluginConnection).Assembly.GetName().Version!.ToString(3) },
                InitializationTimeout = TimeSpan.FromSeconds(90), // npx 第一次运行要下载
                Handlers = new() { NotificationHandlers = [new(NotificationMethods.ToolListChangedNotification, (_, _) => { toolsChanged(); return ValueTask.CompletedTask; })] },
            };
            var client = await McpClient.CreateAsync(transport, options, null, ct).ConfigureAwait(false);
            return new(client, p);
        }
        catch (Exception e) when (e is not PluginException)
        {
            if (p is not null) End(p);
            if (e is OperationCanceledException && ct.IsCancellationRequested) throw;
            CoreLog.Error($"插件 {s.Name} 不能连接", e);
            throw new PluginException(text.Format("plug.connect_failed", Brief(e)), e);
        }
    }

    internal static bool IsFault(Exception e) => e is McpException or IOException or HttpRequestException or JsonException or InvalidOperationException or TimeoutException or Win32Exception;

    internal static string Brief(Exception e)
    {
        var s = Redactor.Clean((e.InnerException ?? e).Message).ReplaceLineEndings(" ");
        return s.Length > 200 ? s[..200] + "…" : s;
    }

    public async Task<IReadOnlyList<PluginTool>> ToolsAsync(CancellationToken ct) => [.. (await _client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false)).Select(t =>
    {
        var p = t.ProtocolTool;
        return new PluginTool(p.Name, p.Description ?? p.Title ?? "", p.InputSchema.ValueKind == JsonValueKind.Object ? p.InputSchema.Clone() : JsonDocument.Parse("""{"type":"object"}""").RootElement,
            p.Annotations is { ReadOnlyHint: true, DestructiveHint: not true });
    })];

    public async Task<ToolResult> CallAsync(string tool, JsonElement args, CancellationToken ct)
    {
        var values = args.ValueKind == JsonValueKind.Object ? args.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()) : [];
        var r = await _client.CallToolAsync(tool, values, cancellationToken: ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        byte[]? png = null;
        foreach (var c in r.Content)
            switch (c)
            {
                case TextContentBlock t: sb.AppendLine(t.Text); break;
                case ImageContentBlock { MimeType: "image/png" } i when png is null: png = i.DecodedData.ToArray(); break;
                case EmbeddedResourceBlock { Resource: TextResourceContents x }: sb.AppendLine(x.Text); break;
                case ResourceLinkBlock l: sb.AppendLine(l.Uri); break;
                default: sb.AppendLine($"[{c.Type}]"); break;
            }
        if (sb.Length == 0 && r.StructuredContent is { } structured) sb.Append(structured.ToString());
        var text = sb.ToString().TrimEnd();
        if (text.Length > MaxText) text = text[..MaxText] + "\n…";
        return r.IsError == true ? ToolResult.Fail(ResultCode.Error, text) : ToolResult.Success(text, png);
    }

    private static void End(Process p)
    {
        ChildProcess.Kill(p);
        p.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        try { await _client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (Exception e) when (IsFault(e) || e is OperationCanceledException) { CoreLog.Info("关闭插件连接：" + e.GetType().Name); }
        if (_process is not null) End(_process);
    }
}
