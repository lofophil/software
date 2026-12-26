using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OmniDeck.Tests.Settings;

/// <param name="Path">With the query.</param>
internal sealed record AiRequest(string Method, string Path, string? Authorization, string? AnthropicVersion, string Body);

/// <summary>Stands for an AI company. It runs on this computer, so no test needs the internet, an account or a real key.</summary>
internal sealed class FakeAiService : IDisposable
{
    public const string Key = "not-a-real-key";
    public const int MostTries = 20;
    private readonly HttpListener _listener;
    private readonly List<AiRequest> _requests = [];

    public FakeAiService() : this(FreePort) { }

    /// <param name="nextPort">Gives a port to try.</param>
    public FakeAiService(Func<int> nextPort)
    {
        (_listener, Address) = Listen(nextPort);
        _ = Task.Run(ServeAsync);
    }

    /// <summary>A port that was free a moment ago can be in use, or registered with Windows without being visible as in use. Then another one is tried.</summary>
    private static (HttpListener, string) Listen(Func<int> nextPort)
    {
        for (var tries = 1; ; tries++)
        {
            var address = $"http://localhost:{nextPort()}";
            var listener = new HttpListener(); // one that failed to start cannot be used again
            try
            {
                listener.Prefixes.Add(address + "/");
                listener.Start();
                return (listener, address);
            }
            catch (HttpListenerException e) when (tries < MostTries)
            {
                listener.Close();
                Console.WriteLine($"{address} cannot be used ({e.ErrorCode}), trying another port.");
            }
        }
    }

    internal static int FreePort()
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        return ((IPEndPoint)free.LocalEndpoint).Port;
    }

    public string Address { get; }

    /// <summary>Status, body and address of a redirection. Changed by the tests.</summary>
    public Func<AiRequest, (int Status, string Body, string? Location)> Answer { get; set; } = OpenAi;

    /// <summary>Holds back every answer until it is completed.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public AiRequest[] Requests
    {
        get { lock (_requests) return [.. _requests]; }
    }

    public static (int, string, string?) OpenAi(AiRequest request) => request.Path switch
    {
        "/models" => (200, """{"object":"list","data":[{"id":"old-model","created":100},{"id":"new-model","created":200}]}""", null),
        "/chat/completions" => (200, """{"choices":[{"index":0,"message":{"role":"assistant","content":" OK "},"finish_reason":"stop"}]}""", null),
        _ => (404, "", null),
    };

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return; // the test is over
            }
            _ = RespondAsync(context);
        }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var request = new AiRequest(context.Request.HttpMethod, context.Request.RawUrl!, context.Request.Headers["Authorization"],
                context.Request.Headers["anthropic-version"], await reader.ReadToEndAsync());
            lock (_requests) _requests.Add(request);
            await Gate;
            var (status, body, location) = Answer(request);
            context.Response.StatusCode = status;
            if (location is not null) context.Response.RedirectLocation = location;
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException)
        {
            // The program has given up waiting, as some tests want it to.
        }
    }

    public void Dispose() => _listener.Close();
}
