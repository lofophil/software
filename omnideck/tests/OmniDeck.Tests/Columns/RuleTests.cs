using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

[TestClass]
public sealed class RuleTests
{
    [TestMethod]
    [DataRow(SoundMode.Auto, true, false)]
    [DataRow(SoundMode.Auto, false, true)]
    [DataRow(SoundMode.Muted, true, true)]
    [DataRow(SoundMode.On, false, false)]
    public void Sound_OnlyTheCurrentColumnPlaysByDefault(SoundMode mode, bool current, bool muted) =>
        Assert.AreEqual(muted, DeckColumn.IsMuted(mode, current));

    [TestMethod]
    [DataRow("https://a.test/login", true, true, 0, NewWindowAction.Popup)]
    [DataRow("about:blank", true, true, 0, NewWindowAction.Popup)]
    [DataRow("https://a.test/login", true, false, 0, NewWindowAction.Ignore)]
    [DataRow("about:blank", true, false, 0, NewWindowAction.Ignore)]
    [DataRow("https://a.test/login", true, true, 4, NewWindowAction.Ignore)]
    [DataRow("file:///C:/x", true, true, 0, NewWindowAction.Ignore)]
    [DataRow("https://a.test/post", false, true, 0, NewWindowAction.External)]
    [DataRow("http://a.test/post", false, true, 0, NewWindowAction.External)]
    [DataRow("https://a.test/ad", false, false, 0, NewWindowAction.Ignore)]
    [DataRow("ms-settings:privacy", false, true, 0, NewWindowAction.Ignore)]
    [DataRow("about:blank", false, true, 0, NewWindowAction.Ignore)]
    public void NewWindow_Rule(string uri, bool sized, bool user, int open, NewWindowAction expected) =>
        Assert.AreEqual(expected, NewWindowRule.Decide(uri, sized, user, open));

    [TestMethod]
    [DataRow("ms-settings:privacy")]
    [DataRow("file:///C:/Windows/notepad.exe")]
    [DataRow("notepad.exe")]
    public void OpenExternal_RefusesAnythingButWebAddresses(string url) => Assert.IsFalse(new SystemActions().OpenExternal(url));

    // ---- Add column dialog ----

    private static void WithModel(Action<AddColumnModel, AccountStore> test)
    {
        var folder = TestApp.NewFolder();
        using (var db = Database.Open(Path.Combine(folder, "omnideck.db")))
        {
            FirstRun.EnsureDefaults(db, "我的平台", "主号");
            var accounts = new AccountStore(db);
            test(new AddColumnModel(accounts, key => key == "Default.NewAccount" ? "账号 {0}" : key), accounts);
        }
        Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public void Add_PlatformUsesExistingAccountByDefault() => WithModel((model, _) =>
    {
        Assert.AreEqual("https://x.com/", model.UrlText);
        Assert.IsTrue(model.CanAdd && model.UseExisting);
        Assert.AreEqual("主号", model.Commit().Account.Name);
    });

    [TestMethod]
    public void Add_SecondAccountOnTheSamePlatform() => WithModel((model, accounts) =>
    {
        model.UseNew = true;
        Assert.AreEqual("账号 2", model.NewName);
        model.NewName = " 主号 ";
        Assert.AreEqual("Add.NameUsed", model.NameError);
        Assert.IsFalse(model.CanAdd);
        model.NewName = "";
        Assert.AreEqual("Add.NameEmpty", model.NameError);
        model.NewName = "备用号";
        var added = model.Commit().Account;
        CollectionAssert.AreEqual(new[] { "主号", "备用号" }, accounts.ForSite("x").ConvertAll(a => a.Name));
        Assert.AreNotEqual(accounts.ForSite("x")[0].Profile, added.Profile);
    });

    [TestMethod]
    public void Add_CustomAddressIsChecked() => WithModel((model, _) =>
    {
        model.Choice = model.Choices[^1];
        Assert.IsTrue(model.IsCustom);
        Assert.IsFalse(model.CanAdd);
        Assert.AreEqual("", model.UrlError, "no complaint before anything is typed");
        model.UrlText = "ftp://example.com/files";
        Assert.AreEqual("Add.UrlNotHttps", model.UrlError);
        Assert.IsFalse(model.CanAdd);
        model.UrlText = "https://www.example.com/a";
        Assert.AreEqual("", model.UrlError);
        Assert.IsTrue(model.UseNew && !model.HasAccounts);
        var (account, url) = model.Commit();
        Assert.AreEqual(("example.com", "账号 1", "https://www.example.com/a"), (account.Site, account.Name, url.AbsoluteUri));
    });

    [TestMethod]
    public void Add_CustomAddressOfAPlatformUsesItsAccounts() => WithModel((model, _) =>
    {
        model.Choice = model.Choices[^1];
        model.UrlText = "https://x.com/i/lists/1";
        Assert.IsTrue(model.UseExisting);
        Assert.AreEqual(("x", "主号"), (model.Commit().Account.Site, model.Commit().Account.Name));
    });

    [TestMethod]
    public void Add_KeepsATypedNameWhenTheSiteChanges() => WithModel((model, _) =>
    {
        model.UseNew = true;
        model.NewName = "工作";
        model.Choice = model.Choices[1];
        Assert.AreEqual("工作", model.NewName);
    });

    // ---- Texts and styles ----

    [TestMethod]
    public Task Texts_BothLanguagesHaveTheSameKeys() => Ui.Run(() =>
    {
        var chinese = Texts.Load("zh-CN");
        var english = Texts.Load("en-US");
        CollectionAssert.AreEquivalent(chinese.Keys, english.Keys);
        foreach (var key in chinese.Keys)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace((string)english[key]), $"{key}");
            Assert.AreEqual(Regex.Count((string)chinese[key], @"\{\d\}"), Regex.Count((string)english[key], @"\{\d\}"), $"{key}");
            Assert.DoesNotMatchRegex(@"\p{IsCJKUnifiedIdeographs}", (string)english[key]);
        }
        return Task.CompletedTask;
    });

    /// <summary>A misspelt DynamicResource fails silently at run time, so every key used in the source is looked up here.</summary>
    [TestMethod]
    public Task Resources_EveryKeyUsedInTheSourceExists() => Ui.Run(() =>
    {
        var folder = new DirectoryInfo(Path.GetDirectoryName(SourceFile())!);
        while (!File.Exists(Path.Combine(folder.FullName, "OmniDeck.sln"))) folder = folder.Parent!;
        var keys = Directory.EnumerateFiles(Path.Combine(folder.FullName, "src", "OmniDeck.App"), "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && (f.EndsWith(".xaml") || f.EndsWith(".cs")))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f),
                @"\{DynamicResource ([\w.]+)\}|SetResourceReference\([\w.]+, ""([\w.]+)""|Texts\.(?:Get|Format)\(""([\w.]+)"""))
            .Select(m => m.Groups.Values.Skip(1).First(g => g.Success).Value)
            .Distinct().ToList();
        Assert.IsGreaterThan(50, keys.Count);
        Assert.AreEqual("", string.Join(", ", keys.Where(k => Application.Current.TryFindResource(k) is null)));
        return Task.CompletedTask;
    });

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
