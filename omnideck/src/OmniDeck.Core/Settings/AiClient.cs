using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OmniDeck.Core.Settings;

public enum AiProblem
{
    NoConnection, TimedOut, KeyRejected, Denied, NoCredit, TooManyRequests, NotFound, TooLong, Rejected, ServiceFailed, NotUnderstood, Refused, NoAnswer,
}

/// <param name="detail">What the service itself says, for the user to read. Never write it to the log.</param>
public sealed class AiException(AiProblem problem, int status = 0, string detail = "", Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public AiProblem Problem { get; } = problem;

    /// <summary>HTTP status, or 0 when no answer came.</summary>
    public int Status { get; } = status;
    public string Detail { get; } = detail;
}

/// <param name="IsComplete">False when the answer was cut off at the length limit of the service.</param>
public sealed record AiAnswer(string Text, bool IsComplete);

/// <summary>
/// The only place of the program that talks to a server by itself. It is called only for something the user has just
/// asked for, and sends the key and the text to the address in the connection and nowhere else.
/// </summary>
public sealed class AiClient : IDisposable
{
    // Checked on 27 December 2026: https://platform.claude.com/docs/en/api/versioning (this version is the current one and
    // refuses temperature, top_p and top_k) and https://platform.claude.com/docs/en/api/overview (the key goes into
    // "Authorization: Bearer"; x-api-key is the older way).
    private const string AnthropicVersion = "2026-10-21";
    private const int AnthropicAnswerTokens = 16000; // this format requires a limit
    private const int LongestDetail = 300;
    private readonly HttpClient _http;
    private readonly TimeSpan _listTimeout;

    public AiClient(TimeSpan? answerTimeout = null, TimeSpan? listTimeout = null)
    {
        _listTimeout = listTimeout ?? TimeSpan.FromSeconds(30);
        _http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, // the key must not follow to another address
            UseCookies = false,
        })
        {
            Timeout = answerTimeout ?? TimeSpan.FromMinutes(5), // models that think first can take minutes
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
        };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Names of the models this key can use, the newest first if the service tells their age.</summary>
    public async Task<IReadOnlyList<string>> ModelsAsync(AiConnection connection, CancellationToken cancel = default)
    {
        var path = connection.Provider.Format == AiFormat.Anthropic ? "/v1/models?limit=1000" : "/models";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(_listTimeout);
        var answer = await SendAsync(connection, HttpMethod.Get, path, null, limit.Token, cancel);
        return Read(() => answer["data"]!.AsArray()
            .Select(m => (Id: (string)m!["id"]!, Created: m["created"] is JsonValue v && v.TryGetValue<long>(out var time) ? time : 0))
            .OrderByDescending(m => m.Created).Select(m => m.Id).Distinct().ToList());
    }

    /// <param name="instructions">What the service should do, for example "Translate into Chinese".</param>
    /// <param name="text">What it should do that with.</param>
    /// <exception cref="AiException">No usable answer.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was used.</exception>
    public async Task<AiAnswer> AskAsync(AiConnection connection, string instructions, string text, CancellationToken cancel = default)
    {
        if (connection.Model.Length == 0) throw new ArgumentException("No model chosen", nameof(connection));
        var isAnthropic = connection.Provider.Format == AiFormat.Anthropic;
        JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };
        var body = isAnthropic
            ? new JsonObject
            {
                ["model"] = connection.Model, ["max_tokens"] = AnthropicAnswerTokens, ["system"] = instructions,
                ["messages"] = new JsonArray(Message("user", text)),
            }
            : new JsonObject
            {
                ["model"] = connection.Model, ["messages"] = new JsonArray(Message("system", instructions), Message("user", text)),
            };
        var answer = await SendAsync(connection, HttpMethod.Post, isAnthropic ? "/v1/messages" : "/chat/completions", body, cancel, cancel);

        var (words, end) = Read(() => isAnthropic
            // Other blocks hold the thinking of the model.
            ? (string.Concat(answer["content"]!.AsArray().Where(b => (string?)b!["type"] == "text").Select(b => (string?)b!["text"])), (string?)answer["stop_reason"])
            : ((string?)answer["choices"]![0]!["message"]!["content"] ?? "", (string?)answer["choices"]![0]!["finish_reason"]));
        if (end is "refusal" or "content_filter") throw new AiException(AiProblem.Refused);
        if (string.IsNullOrWhiteSpace(words)) throw new AiException(AiProblem.NoAnswer);
        return new AiAnswer(words.Trim(), end is not ("length" or "max_tokens" or "model_context_window_exceeded"));
    }

    private async Task<JsonNode> SendAsync(AiConnection connection, HttpMethod method, string path, JsonObject? body, CancellationToken limit, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, connection.Address + path);
        if (connection.Key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Key);
        if (connection.Provider.Format == AiFormat.Anthropic) request.Headers.Add("anthropic-version", AnthropicVersion);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        int status;
        string content;
        try
        {
            // On another thread: Windows may look for a proxy before the first request, and the window would stand still that long.
            using var response = await Task.Run(() => _http.SendAsync(request, limit), limit);
            status = (int)response.StatusCode;
            content = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(limit));
        }
        catch (OperationCanceledException e) when (!cancel.IsCancellationRequested)
        {
            throw new AiException(AiProblem.TimedOut, inner: e);
        }
        catch (HttpRequestException e)
        {
            throw new AiException(AiProblem.NoConnection, inner: e);
        }
        if (status is < 200 or > 299) throw Failure(status, content, connection.Key);
        return Read(() => JsonNode.Parse(content)!);
    }

    /// <summary>Turns an answer of an unexpected shape, for example a web page, into one kind of error.</summary>
    private static T Read<T>(Func<T> read)
    {
        try
        {
            return read() ?? throw new AiException(AiProblem.NotUnderstood);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or ArgumentException or FormatException)
        {
            throw new AiException(AiProblem.NotUnderstood, inner: e);
        }
    }

    private static AiException Failure(int status, string content, string key)
    {
        var (message, code) = ("", "");
        try
        {
            var root = JsonNode.Parse(content);
            if (root is JsonArray { Count: > 0 } list) root = list[0]; // Google puts the error into a list
            if (root is JsonObject o)
            {
                var error = o["error"] as JsonObject ?? o;
                message = (error["message"] ?? o["error"] as JsonValue)?.ToString() ?? "";
                code = $"{error["code"]} {error["type"]}";
            }
        }
        catch (JsonException)
        {
            // Not from the service itself but, for example, from a proxy. The status says enough.
        }

        // Several companies answer "too many requests" when the money is used up.
        var isMoney = new[] { "quota", "balance", "spend_limit", "usage_limit", "billing", "arrear" }.Any(w => code.Contains(w, StringComparison.OrdinalIgnoreCase));
        var problem = status switch
        {
            (int)HttpStatusCode.Unauthorized => AiProblem.KeyRejected,
            (int)HttpStatusCode.PaymentRequired => AiProblem.NoCredit,
            (int)HttpStatusCode.Forbidden => AiProblem.Denied,
            (int)HttpStatusCode.NotFound or (>= 300 and < 400) or (int)HttpStatusCode.MethodNotAllowed => AiProblem.NotFound,
            (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.GatewayTimeout => AiProblem.TimedOut,
            (int)HttpStatusCode.RequestEntityTooLarge => AiProblem.TooLong,
            (int)HttpStatusCode.TooManyRequests => isMoney ? AiProblem.NoCredit : AiProblem.TooManyRequests,
            >= 500 => AiProblem.ServiceFailed,
            _ => AiProblem.Rejected,
        };
        if (problem == AiProblem.KeyRejected) message = ""; // some repeat a part of the key
        if (key.Length > 0) message = message.Replace(key, "***");
        message = string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return new AiException(problem, status, message.Length > LongestDetail ? message[..LongestDetail] + "…" : message);
    }
}
