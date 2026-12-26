using System.IO;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

[TestClass]
public sealed class AccountTests
{
    private readonly string _folder = TestApp.NewFolder();
    private readonly Database _db;
    private readonly AccountStore _accounts;
    private readonly AccountService _service;

    public AccountTests()
    {
        _db = Database.Open(Path.Combine(_folder, "omnideck.db"));
        _accounts = new AccountStore(_db);
        _service = new AccountService(_db, _accounts, Path.Combine(_folder, "WebView2"), new AppLog(Path.Combine(_folder, "logs")));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _db.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class Eraser(Action<string> erase) : IProfileEraser
    {
        public Task EraseAsync(string profile)
        {
            erase(profile);
            return Task.CompletedTask;
        }
    }

    private string CreateProfileFolder(Account account)
    {
        var folder = _service.ProfileFolder(account.Profile);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Cookies"), "x");
        return folder;
    }

    [TestMethod]
    [DataRow("https://www.youtube.com/", "https://www.youtube.com/")]
    [DataRow("  HTTPS://Example.com/a?b=c#d ", "https://example.com/a?b=c#d")]
    [DataRow("reddit.com/r/all", "https://reddit.com/r/all")]
    [DataRow("example.com:8443/x", "https://example.com:8443/x")]
    [DataRow("https://localhost:5001/", "https://localhost:5001/")]
    public void UrlRule_Accepts(string text, string expected)
    {
        Assert.IsTrue(UrlRule.TryParse(text, out var uri));
        Assert.AreEqual(expected, uri.AbsoluteUri);
    }

    [TestMethod]
    [DataRow(null, UrlProblem.Empty)]
    [DataRow("   ", UrlProblem.Empty)]
    [DataRow("http://example.com/", UrlProblem.NotHttps)]
    [DataRow("ftp://example.com/files", UrlProblem.NotHttps)]
    [DataRow("file:///C:/a.html", UrlProblem.NotHttps)]
    [DataRow("javascript:alert(1)", UrlProblem.NotHttps)]
    [DataRow("data:text/html,x", UrlProblem.NotHttps)]
    [DataRow("about:blank", UrlProblem.NotHttps)]
    [DataRow("edge://settings", UrlProblem.NotHttps)]
    [DataRow(@"C:\a.html", UrlProblem.NotHttps)]
    [DataRow("https://user@example.com/", UrlProblem.HasUserName)]
    [DataRow("https://x.com@example.com/", UrlProblem.HasUserName)]
    [DataRow("me@example.com", UrlProblem.HasUserName)]
    [DataRow("https://", UrlProblem.Invalid)]
    [DataRow("https:example.com", UrlProblem.Invalid)]
    [DataRow(@"\\server\share", UrlProblem.Invalid)]
    [DataRow("two words.com", UrlProblem.Invalid)]
    [DataRow("news", UrlProblem.Invalid)]
    public void UrlRule_Rejects(string? text, UrlProblem expected)
    {
        Assert.AreEqual(expected, UrlRule.Check(text, out var uri));
        Assert.IsNull(uri);
    }

    [TestMethod]
    [DataRow("https://x.com/home", "x")]
    [DataRow("https://mobile.twitter.com/", "x")]
    [DataRow("https://m.facebook.com/", "facebook")]
    [DataRow("https://www.tiktok.com/@a", "tiktok")]
    [DataRow("https://netflix.com/", "netflix.com")]
    [DataRow("https://x.com.evil.example/", "x.com.evil.example")]
    [DataRow("https://www.reddit.com/", "reddit")]
    [DataRow("https://www.example.com/", "example.com")]
    public void Site_GroupsByPlatformOrDomain(string url, string site) => Assert.AreEqual(site, Platform.SiteOf(new Uri(url)));

    [TestMethod]
    public void SuggestName_SkipsUsedNames()
    {
        Assert.AreEqual("账号 1", _accounts.SuggestName("x", "账号 {0}"));
        _accounts.Create("x", "主号");
        _accounts.Create("x", "账号 3");
        Assert.AreEqual("账号 4", _accounts.SuggestName("x", "账号 {0}"));
        Assert.AreEqual("账号 1", _accounts.SuggestName("facebook", "账号 {0}"));
    }

    [TestMethod]
    public async Task Clear_ErasesOnlyThatAccount()
    {
        var a = _accounts.Create("x", "主号");
        var b = _accounts.Create("x", "备用号");
        var folderA = CreateProfileFolder(a);
        var folderB = CreateProfileFolder(b);

        var result = await _service.ClearAsync(a.Id, new Eraser(_ => Directory.Delete(folderA, true)));

        Assert.AreEqual(ClearResult.Cleared, result);
        Assert.AreNotEqual(a.Profile, _accounts.Find(a.Id)!.Profile);
        Assert.AreEqual(b, _accounts.Find(b.Id));
        Assert.IsTrue(File.Exists(Path.Combine(folderB, "Cookies")));
        Assert.IsEmpty(_service.Pending());
    }

    [TestMethod]
    public async Task Clear_WhenErasingFails_FinishesOnNextStart()
    {
        var account = _accounts.Create("x", "主号");
        var folder = CreateProfileFolder(account);

        var result = await _service.ClearAsync(account.Id, new Eraser(_ => throw new IOException("busy")));

        Assert.AreEqual(ClearResult.FinishesOnNextStart, result);
        Assert.AreNotEqual(account.Profile, _accounts.Find(account.Id)!.Profile, "the old login must never come back");
        CollectionAssert.AreEqual(new[] { account.Profile }, _service.Pending());

        _service.PurgePending();
        Assert.IsFalse(Directory.Exists(folder));
        Assert.IsEmpty(_service.Pending());
    }

    [TestMethod]
    public void Purge_KeepsWaitingWhileFilesAreInUse()
    {
        var account = _accounts.Create("x", "主号");
        var folder = CreateProfileFolder(account);
        _db.Execute("INSERT INTO pending_delete VALUES($p)", ("$p", account.Profile));
        using (File.Open(Path.Combine(folder, "Cookies"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            _service.PurgePending();
            Assert.HasCount(1, _service.Pending());
        }
        _service.PurgePending();
        Assert.IsEmpty(_service.Pending());
    }

    [TestMethod]
    public void Purge_IgnoresNamesTheAppCannotHaveWritten()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "keep")).FullName;
        _db.Execute("INSERT INTO pending_delete VALUES($p)", ("$p", @"x\..\..\..\keep"));
        _service.PurgePending();
        Assert.IsTrue(Directory.Exists(outside));
    }
}
