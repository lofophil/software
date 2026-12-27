using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using OmniDeck.App.Settings;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Settings;

/// <summary>AI services without a window: what is saved, what is sent, and what errors mean.</summary>
[TestClass]
public sealed class AiRuleTests
{
    private const string Key = FakeAiService.Key;
    private static AiProvider Provider(string id) => AiProviders.Find(id)!;
    private static Database NewDatabase() => Database.Open(Path.Combine(TestApp.NewFolder(), "omnideck.db"));

    // ---- Services and addresses ----

    [TestMethod]
    public void Providers_IncludeTheRequestedCompaniesAndHaveSafeAddresses()
    {
        CollectionAssert.IsSubsetOf(new[] { "openai", "anthropic", "deepseek", AiProviders.CustomId }, AiProviders.All.Select(p => p.Id).ToArray());
        CollectionAssert.AllItemsAreUnique(AiProviders.All.Select(p => p.Id).ToArray());
        foreach (var provider in AiProviders.All.Where(p => !p.IsCustom))
        {
            Assert.IsTrue(AiAddress.TryParse(provider.Address, out var address), provider.Id);
            Assert.AreEqual(provider.Address, address);
            Assert.StartsWith("https://", provider.Address);
            Assert.StartsWith("https://", provider.KeyPage);
        }
        Assert.IsNull(AiProviders.Find("unknown"));
        Assert.IsNull(AiProviders.Find(null));
    }

    [TestMethod]
    [DataRow(" https://api.example.com/v1/ ", "https://api.example.com/v1")]
    [DataRow("https://api.example.com/v1/chat/completions", "https://api.example.com/v1")]
    [DataRow("https://api.example.com", "https://api.example.com")]
    [DataRow("http://localhost:11434/v1", "http://localhost:11434/v1")]
    [DataRow("http://127.0.0.1:1234/v1", "http://127.0.0.1:1234/v1")]
    public void Address_IsAccepted(string text, string expected)
    {
        Assert.IsTrue(AiAddress.TryParse(text, out var address));
        Assert.AreEqual(expected, address);
    }

    [TestMethod]
    [DataRow("http://api.example.com/v1")] // the key would travel unprotected
    [DataRow("http://localhost.example.com/v1")]
    [DataRow("https://name:secret@example.com")]
    [DataRow("https://api.example.com/v1?key=1")]
    [DataRow("ftp://api.example.com")]
    [DataRow("file:///C:/a")]
    [DataRow("api.example.com")]
    [DataRow("")]
    public void Address_IsRefused(string text) => Assert.IsFalse(AiAddress.TryParse(text, out _));

    // ---- Saving ----

    [TestMethod]
    public void Key_IsSavedEncryptedAndSurvivesAReopen()
    {
        var folder = TestApp.NewFolder();
        var file = Path.Combine(folder, "omnideck.db");
        using (var db = Database.Open(file))
        {
            var settings = new AiSettings(db, new WindowsSecretBox());
            settings.SetKey(Provider("deepseek"), $"  {Key}\r\n");
            settings.SetModel(Provider("deepseek"), "some-model");
            Assert.IsTrue(db.GetSetting("ai.deepseek.key") is { Length: > 0 } saved && !saved.Contains(Key));
        }
        using (var db = Database.Open(file))
        {
            var connection = new AiSettings(db, new WindowsSecretBox()).Connect(Provider("deepseek"))!;
            Assert.AreEqual((Key, "some-model", "https://api.deepseek.com"), (connection.Key, connection.Model, connection.Address));
            Assert.DoesNotContain(Key, connection.ToString());
        }
        foreach (var path in Directory.GetFiles(folder)) // also the backup and the journal
            Assert.IsLessThan(0, File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Key)), Path.GetFileName(path));
    }

    [TestMethod]
    public void Key_OfAnotherComputerCountsAsMissing()
    {
        using var db = NewDatabase();
        var settings = new AiSettings(db, new WindowsSecretBox());
        foreach (var broken in new[] { "not base64!", Convert.ToBase64String(new byte[200]) })
        {
            db.SetSetting("ai.openai.key", broken);
            Assert.AreEqual(AiKeyState.Unreadable, settings.KeyState(Provider("openai")));
            Assert.IsNull(settings.Connect(Provider("openai")));
        }
        settings.SetKey(Provider("openai"), Key);
        Assert.AreEqual(AiKeyState.Saved, settings.KeyState(Provider("openai")));
        settings.RemoveKey(Provider("openai"));
        Assert.AreEqual(AiKeyState.None, settings.KeyState(Provider("openai")));
    }

    [TestMethod]
    [DataRow("sk-abc_123", true)]
    [DataRow(" sk-abc \r\n", true)]
    [DataRow("", false)]
    [DataRow("sk abc", false)]
    [DataRow("sk-a\r\nX-Header: b", false)]
    [DataRow("密钥", false)]
    public void Key_MustFitIntoAHeader(string text, bool isKey) => Assert.AreEqual(isKey, AiSettings.IsKey(text));

    [TestMethod]
    public void Several_CanBeSetUpAndOneIsTheDefault()
    {
        using var db = NewDatabase();
        var settings = new AiSettings(db, new WindowsSecretBox());
        var changes = 0;
        settings.Changed += () => changes++;
        Assert.IsNull(settings.Default);
        Assert.IsEmpty(settings.Ready);

        var (openAi, claude) = (Provider("openai"), Provider("anthropic"));
        settings.SetKey(claude, Key);
        Assert.IsFalse(settings.IsReady(claude), "there is no model yet");
        settings.SetModel(claude, "claude-model");
        Assert.AreSame(claude, settings.Default);
        settings.SetKey(openAi, Key + "2");
        settings.SetModel(openAi, "gpt-model");
        CollectionAssert.AreEqual(new[] { openAi, claude }, settings.Ready.ToArray());
        settings.SetDefault(claude);
        Assert.AreSame(claude, settings.Default);
        Assert.AreEqual((Key, Key + "2"), (settings.Connect(claude)!.Key, settings.Connect(openAi)!.Key));
        Assert.AreEqual(5, changes);
        settings.SetModel(claude, "claude-model");
        Assert.AreEqual(5, changes, "the same value is no change");

        settings.RemoveKey(claude);
        Assert.AreSame(openAi, settings.Default, "a service that cannot answer is not the default");
    }

    [TestMethod]
    public void Address_CanBeChangedAndRestored()
    {
        using var db = NewDatabase();
        var settings = new AiSettings(db, new WindowsSecretBox());
        var (qwen, custom) = (Provider("qwen"), Provider(AiProviders.CustomId));
        Assert.IsTrue(settings.TrySetAddress(qwen, "https://workspace.example.com/compatible-mode/v1/"));
        Assert.AreEqual("https://workspace.example.com/compatible-mode/v1", settings.Address(qwen));
        Assert.IsFalse(settings.TrySetAddress(qwen, "http://workspace.example.com"));
        Assert.AreEqual("https://workspace.example.com/compatible-mode/v1", settings.Address(qwen), "the last good one stays");
        Assert.IsTrue(settings.TrySetAddress(qwen, " "));
        Assert.AreEqual(qwen.Address, settings.Address(qwen));

        Assert.IsNull(settings.Connect(custom), "no address yet");
        settings.TrySetAddress(custom, "http://localhost:11434/v1");
        settings.SetModel(custom, "local-model");
        Assert.IsTrue(settings.IsReady(custom), "a service on this computer needs no key");
    }

    // ---- Requests ----

    private static AiConnection To(FakeAiService service, string provider = "openai", string model = "new-model", string key = Key) =>
        new(Provider(provider), service.Address, key, model);

    [TestMethod]
    public async Task OpenAiFormat_SendsAndReadsWhatTheDocumentationSays()
    {
        using var service = new FakeAiService();
        using var client = new AiClient();
        CollectionAssert.AreEqual(new[] { "new-model", "old-model" }, (await client.ModelsAsync(To(service))).ToArray(), "newest first");
        var answer = await client.AskAsync(To(service), "翻译成中文", "Hello \"world\"\n第二行");
        Assert.AreEqual(new AiAnswer("OK", true), answer);

        var (list, ask) = (service.Requests[0], service.Requests[1]);
        Assert.AreEqual(("GET", "/models", "Bearer " + Key, null), (list.Method, list.Path, list.Authorization, list.AnthropicVersion));
        Assert.AreEqual(("POST", "/chat/completions", "Bearer " + Key), (ask.Method, ask.Path, ask.Authorization));
        var body = JsonNode.Parse(ask.Body)!;
        Assert.AreEqual("new-model", (string?)body["model"]);
        CollectionAssert.AreEqual(new[] { "system: 翻译成中文", "user: Hello \"world\"\n第二行" },
            body["messages"]!.AsArray().Select(m => $"{m!["role"]}: {m["content"]}").ToArray());
    }

    [TestMethod]
    public async Task AnthropicFormat_SendsAndReadsWhatTheDocumentationSays()
    {
        using var service = new FakeAiService
        {
            Answer = r => r.Method == "GET"
                ? (200, """{"data":[{"id":"claude-b","created_at":"2026-09-21T00:00:00Z"},{"id":"claude-a"}],"has_more":false}""", null)
                : (200, """{"content":[{"type":"thinking","thinking":"hm"},{"type":"text","text":"你"},{"type":"text","text":"好"}],"stop_reason":"max_tokens"}""", null),
        };
        using var client = new AiClient();
        CollectionAssert.AreEqual(new[] { "claude-b", "claude-a" }, (await client.ModelsAsync(To(service, "anthropic"))).ToArray(), "order of the service");
        Assert.AreEqual(new AiAnswer("你好", IsComplete: false), await client.AskAsync(To(service, "anthropic"), "Translate", "Hello"));

        var (list, ask) = (service.Requests[0], service.Requests[1]);
        Assert.AreEqual(("/v1/models?limit=1000", "Bearer " + Key, "2026-10-21"), (list.Path, list.Authorization, list.AnthropicVersion));
        Assert.AreEqual(("/v1/messages", "Bearer " + Key, "2026-10-21"), (ask.Path, ask.Authorization, ask.AnthropicVersion));
        var body = JsonNode.Parse(ask.Body)!;
        Assert.AreEqual(("Translate", "user", "Hello"),
            ((string?)body["system"], (string?)body["messages"]![0]!["role"], (string?)body["messages"]![0]!["content"]));
        Assert.IsGreaterThan(0, (int)body["max_tokens"]!);
        foreach (var refused in new[] { "temperature", "top_p", "top_k" }) Assert.IsNull(body[refused], refused + " is an error in this version");
    }

    [TestMethod]
    public async Task Service_WithoutAKeyGetsNoKeyHeader()
    {
        using var service = new FakeAiService();
        using var client = new AiClient();
        await client.ModelsAsync(To(service, AiProviders.CustomId, key: ""));
        Assert.IsNull(service.Requests.Single().Authorization);
    }

    /// <summary>Another program can take the port between finding it and using it. That once failed a test that had nothing to do with it.</summary>
    [TestMethod]
    public async Task FakeService_TakesAnotherPortWhenOneIsInUse()
    {
        using var first = new FakeAiService();
        var used = new Uri(first.Address).Port;
        var tries = 0;
        using var second = new FakeAiService(() => ++tries <= 2 ? used : FakeAiService.FreePort());
        Assert.AreEqual(3, tries);
        Assert.AreNotEqual(first.Address, second.Address);
        using var client = new AiClient();
        await client.ModelsAsync(To(second));
        Assert.HasCount(1, second.Requests);
        Assert.IsEmpty(first.Requests);

        tries = 0;
        Assert.ThrowsExactly<System.Net.HttpListenerException>(() => new FakeAiService(() => { tries++; return used; }));
        Assert.AreEqual(FakeAiService.MostTries, tries, "it does not try for ever");
    }

    // ---- Errors ----

    private static async Task<AiException> Fails(FakeAiService service, AiClient? client = null)
    {
        using var own = client ?? new AiClient();
        return await Assert.ThrowsExactlyAsync<AiException>(() => own.AskAsync(To(service), "a", "b"));
    }

    [TestMethod]
    [DataRow(401, """{"error":{"message":"Incorrect API key provided: sk-exam***","code":"invalid_api_key"}}""", AiProblem.KeyRejected, "")]
    [DataRow(402, """{"error":{"message":"Insufficient Balance"}}""", AiProblem.NoCredit, "Insufficient Balance")]
    [DataRow(403, """{"error":{"message":"Country not supported"}}""", AiProblem.Denied, "Country not supported")]
    [DataRow(404, """{"error":{"message":"The model does not exist","code":"model_not_found"}}""", AiProblem.NotFound, "The model does not exist")]
    [DataRow(413, "", AiProblem.TooLong, "")]
    [DataRow(429, """{"error":{"message":"Slow down","type":"rate_limit_error","code":"slow_down"}}""", AiProblem.TooManyRequests, "Slow down")]
    [DataRow(429, """{"error":{"message":"Add credits","type":"insufficient_quota","code":"credit_balance_exhausted"}}""", AiProblem.NoCredit, "Add credits")]
    [DataRow(400, """[{"error":{"code":400,"message":"API key not valid.\nPlease pass a valid key.","status":"INVALID_ARGUMENT"}}]""", AiProblem.Rejected, "API key not valid. Please pass a valid key.")]
    [DataRow(400, """{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens: too large"}}""", AiProblem.Rejected, "max_tokens: too large")]
    [DataRow(400, """{"error":"plain text"}""", AiProblem.Rejected, "plain text")]
    [DataRow(504, "<html>Gateway", AiProblem.TimedOut, "")]
    [DataRow(529, """{"error":{"type":"overloaded_error","message":"Overloaded"}}""", AiProblem.ServiceFailed, "Overloaded")]
    [DataRow(502, "<html>Bad gateway", AiProblem.ServiceFailed, "")]
    public async Task Failure_IsExplained(int status, string body, AiProblem problem, string detail)
    {
        using var service = new FakeAiService { Answer = _ => (status, body, null) };
        var error = await Fails(service);
        Assert.AreEqual((problem, status, detail), (error.Problem, error.Status, error.Detail));
    }

    [TestMethod]
    [DataRow("<!doctype html><title>Welcome</title>", AiProblem.NotUnderstood)]
    [DataRow("{}", AiProblem.NotUnderstood)]
    [DataRow("null", AiProblem.NotUnderstood)]
    [DataRow("""{"choices":[]}""", AiProblem.NotUnderstood)]
    [DataRow("""{"choices":[{"message":{"content":null},"finish_reason":"stop"}]}""", AiProblem.NoAnswer)]
    [DataRow("""{"choices":[{"message":{"content":""},"finish_reason":"content_filter"}]}""", AiProblem.Refused)]
    public async Task UnusableAnswer_IsExplained(string body, AiProblem problem)
    {
        using var service = new FakeAiService { Answer = _ => (200, body, null) };
        Assert.AreEqual(problem, (await Fails(service)).Problem);
    }

    [TestMethod]
    public async Task Failure_NeverCarriesTheKey()
    {
        var body = new JsonObject { ["error"] = new JsonObject { ["message"] = $"Bad key {Key} {new string('x', 1000)}" } }.ToJsonString();
        using var service = new FakeAiService { Answer = _ => (400, body, null) };
        var error = await Fails(service);
        Assert.StartsWith("Bad key *** xxx", error.Detail);
        Assert.IsLessThan(320, error.Detail.Length);
        Assert.DoesNotContain(Key, error.ToString());
    }

    [TestMethod]
    public async Task Redirection_IsNotFollowedWithTheKey()
    {
        using var other = new FakeAiService();
        using var service = new FakeAiService();
        service.Answer = _ => (307, "", other.Address + "/chat/completions");
        Assert.AreEqual(AiProblem.NotFound, (await Fails(service)).Problem);
        Assert.IsEmpty(other.Requests);
    }

    [TestMethod]
    public async Task NoAnswer_EndsInsteadOfWaitingForEver()
    {
        var gate = new TaskCompletionSource();
        using var service = new FakeAiService { Gate = gate.Task };
        var quick = TimeSpan.FromMilliseconds(300);
        Assert.AreEqual(AiProblem.TimedOut, (await Fails(service, new AiClient(answerTimeout: quick))).Problem);
        using (var client = new AiClient(listTimeout: quick))
        {
            var error = await Assert.ThrowsExactlyAsync<AiException>(() => client.ModelsAsync(To(service)));
            Assert.AreEqual(AiProblem.TimedOut, error.Problem);
            using var cancel = new CancellationTokenSource(quick);
            await Assert.ThrowsAsync<OperationCanceledException>(() => client.AskAsync(To(service), "a", "b", cancel.Token));
        }
        gate.SetResult();

        service.Dispose();
        Assert.AreEqual(AiProblem.NoConnection, (await Fails(service)).Problem);
    }
}
