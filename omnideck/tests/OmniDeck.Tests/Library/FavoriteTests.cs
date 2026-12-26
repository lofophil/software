using System.IO;
using System.Text;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Library;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Library;

/// <summary>A clock that moves on by one minute each time it is read.</summary>
internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 24, 1, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now = _now.AddMinutes(1);
}

/// <summary>Reads CSV the way Excel does: byte order mark, comma, quotes, line breaks inside quotes.</summary>
internal static class CsvReader
{
    public static List<string[]> Read(string file)
    {
        var bytes = File.ReadAllBytes(file);
        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3], "without the mark Excel reads Chinese as garbage");
        var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 3, bytes.Length - 3);
        var (rows, row, field, quoted) = (new List<string[]>(), new List<string>(), new StringBuilder(), false);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r')
            {
                Assert.AreEqual('\n', text[++i], "lines end with CRLF");
                row.Add(field.ToString());
                field.Clear();
                rows.Add([.. row]);
                row.Clear();
            }
            else field.Append(c);
        }
        Assert.IsFalse(quoted);
        Assert.IsEmpty(row, "the last line is complete");
        return rows;
    }
}

[TestClass]
public sealed class FavoriteTests
{
    private static readonly string[] Headers = ["标题", "网址", "标签", "备注", "文字", "网站", "账号", "收藏时间"];
    private readonly string _folder = TestApp.NewFolder();
    private Database _db = null!;
    private FavoriteStore _store = null!;
    private FavoriteSearch _search = null!;

    [TestInitialize]
    public void Open()
    {
        _db = Database.Open(Path.Combine(_folder, "omnideck.db"));
        _store = new FavoriteStore(_db, new TestClock());
        _search = new FavoriteSearch(_db);
    }

    [TestCleanup]
    public void Close()
    {
        _db.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private Favorite Add(string path, string title, string tags = "", string note = "", string text = "", long? account = null)
    {
        var saved = _store.Save(new Uri("https://a.test/" + path), title, account, text);
        _store.Edit(saved.Id, title, tags, note);
        return _store.Get(saved.Id)!;
    }

    private string Found(string words) => string.Join(",", _search.Find(words).Select(f => f.Url[(f.Url.LastIndexOf('/') + 1)..]));

    // ---- Saving ----

    [TestMethod]
    public void Save_KeepsAddressTitleSiteAndAccount()
    {
        var account = new AccountStore(_db).Create("x", "主号");
        var saved = _store.Save(new Uri("https://x.com/sample/status/1?s=20"), "  示例用户甲：\n 天气预报更新 ", account.Id);
        Assert.AreEqual(("https://x.com/sample/status/1?s=20", "示例用户甲： 天气预报更新", "x", (long?)account.Id, ""),
            (saved.Url, saved.Title, saved.Site, saved.AccountId, saved.Text));
        Assert.AreEqual(new DateTimeOffset(2026, 12, 24, 1, 1, 0, TimeSpan.Zero), saved.CreatedAt);
        Assert.IsNull(saved.DeletedAt);
        Assert.AreEqual("https://a.test/", _store.Save(new Uri("https://a.test/"), " \n", null).Title, "no title: the address");
    }

    [TestMethod]
    public void Save_SamePageTwiceKeepsOneWithItsTagsAndNote()
    {
        var first = Add("1", "天气预报", "天气 周末", "再看一次");
        var again = _store.Save(new Uri("https://a.test/1"), "另一个标题", null);
        Assert.AreEqual(first, again);
        Assert.AreEqual(1, _store.Count());
        Assert.AreEqual(first, _store.FindPage("https://a.test/1"));
        Assert.IsNull(_store.FindPage("https://a.test/2"));
        Assert.IsNull(_store.FindPage("about:blank"));
    }

    [TestMethod]
    public void Save_TextsOfOnePageAreSeparateAndDoNotMarkThePage()
    {
        var one = _store.Save(new Uri("https://a.test/1"), "页", null, " 第一段\n第二行 ");
        var two = _store.Save(new Uri("https://a.test/1"), "页", null, "另一段");
        Assert.AreNotEqual(one.Id, two.Id);
        Assert.AreEqual("第一段\n第二行", one.Text);
        Assert.AreEqual(one.Id, _store.Save(new Uri("https://a.test/1"), "页", null, "第一段\n第二行").Id);
        Assert.IsNull(_store.FindPage("https://a.test/1"), "removing the star must not delete a saved text");
        Assert.AreNotEqual(one.Id, _store.Save(new Uri("https://a.test/1"), "页", null).Id);
        Assert.AreEqual(3, _store.Count());
    }

    [TestMethod]
    public void Save_AgainTakesItOutOfTheRecycleBinAndToTheTop()
    {
        var first = Add("1", "一", "标签");
        Add("2", "二");
        _store.MoveToTrash(first.Id);
        Assert.IsNull(_store.FindPage(first.Url));
        var again = _store.Save(new Uri(first.Url), "一", null);
        Assert.AreEqual((first.Id, "标签"), (again.Id, again.Tags));
        Assert.AreEqual(first.Id, _store.All()[0].Id);
        Assert.AreEqual((2, 0), (_store.Count(), _store.TrashCount()));
    }

    [TestMethod]
    [DataRow("https://a.test/1", true)]
    [DataRow("http://a.test/1", true)]
    [DataRow("https://name:secret@example.com/", false)]
    [DataRow("javascript:alert(1)", false)]
    [DataRow("file:///C:/x", false)]
    [DataRow("about:blank", false)]
    [DataRow("https://accounts.google.com/v3/signin/identifier?TL=1", false)]
    [DataRow("https://xui.ptlogin2.qq.com/cgi-bin/xlogin?daid=5", false)]
    [DataRow("https://www.zhihu.com/signin?next=%2F", false)]
    [DataRow("https://www.zhihu.com/question/1", true)]
    [DataRow("https://www.xiaohongshu.com/explore/1?xsec_token=1", true)]
    [DataRow("https://mp.weixin.qq.com/s/1", true)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void Address_OnlyPlainWebPages(string? url, bool expected) => Assert.AreEqual(expected, Favorite.TryParseUrl(url, out _));

    /// <summary>The address of a sign-in page can hold one-time codes, and favourites are plain text.</summary>
    [TestMethod]
    public void Address_StartPagesOfEveryPlatformButNotTheirSignInPages()
    {
        foreach (var platform in Platform.All)
        {
            Assert.IsTrue(Favorite.TryParseUrl(platform.HomeUrl, out _), platform.Site);
            if (platform.SignInUrl != platform.HomeUrl) Assert.IsFalse(Favorite.TryParseUrl(platform.SignInUrl, out _), platform.Site);
        }
    }

    [TestMethod]
    public void Save_RefusesOtherAddresses() =>
        Assert.ThrowsExactly<ArgumentException>(() => _store.Save(new Uri("https://name:secret@example.com/"), "x", null));

    [TestMethod]
    [DataRow("天气 周末", "天气 周末")]
    [DataRow("  天气\u3000周末,#摄影，海边、天气 \n Photo photo ", "天气 周末 摄影 海边 Photo")]
    [DataRow(" # ,", "")]
    [DataRow("#天气# #周末##出行#", "天气 周末 出行")] // copied from Weibo
    [DataRow("#天气#周末 ＃摄影", "天气 周末 摄影")]
    [DataRow("C# F#", "C# F#")]
    [DataRow(null, "")]
    public void Tags_AreCleaned(string? typed, string expected) => Assert.AreEqual(expected, Favorite.CleanTags(typed));

    [TestMethod]
    public void Edit_ChangesTheWordsAndKeepsTheRest()
    {
        var before = Add("1", "旧标题", text: "原文");
        _store.Edit(before.Id, " 新标题 ", "甲 甲 乙", " 两行\n备注 ");
        Assert.AreEqual(before with { Title = "新标题", Tags = "甲 乙", Note = "两行\n备注" }, _store.Get(before.Id));
        _store.Edit(before.Id, " ", "", "");
        Assert.AreEqual(before with { Title = "新标题" }, _store.Get(before.Id), "a favourite always has a title");
    }

    [TestMethod]
    public void Favorites_SurviveReopeningAndTheEndOfTheirAccount()
    {
        var account = new AccountStore(_db).Create("a.test", "甲");
        var saved = Add("1", "标题", "标签", "备注", "文字", account.Id);
        _db.Dispose();
        _db = Database.Open(Path.Combine(_folder, "omnideck.db"));
        _store = new FavoriteStore(_db);
        Assert.AreEqual(saved, _store.All().Single());
        _db.Execute("DELETE FROM accounts");
        Assert.AreEqual(saved with { AccountId = null }, _store.All().Single());
    }

    // ---- Recycle bin ----

    [TestMethod]
    public void Trash_DeleteRestoreAndDeleteForever()
    {
        var (a, b, c) = (Add("a", "一"), Add("b", "二"), Add("c", "三"));
        _store.DeleteForever(a.Id);
        Assert.AreEqual(3, _store.Count(), "nothing is lost without passing through the recycle bin");

        _store.MoveToTrash(c.Id);
        _store.MoveToTrash(a.Id);
        CollectionAssert.AreEqual(new[] { a.Id, c.Id }, _store.Trash().ConvertAll(f => f.Id), "last deleted first");
        CollectionAssert.AreEqual(new[] { b.Id }, _store.All().ConvertAll(f => f.Id));
        Assert.AreEqual("", Found("三"));

        _store.Restore(c.Id);
        Assert.AreEqual(c, _store.Get(c.Id));
        Assert.AreEqual("c", Found("三"));
        CollectionAssert.AreEqual(new[] { c.Id, b.Id }, _store.All().ConvertAll(f => f.Id), "back in its old place");

        _store.DeleteForever(a.Id);
        Assert.IsNull(_store.Get(a.Id));
        _store.MoveToTrash(b.Id);
        _store.EmptyTrash();
        Assert.AreEqual((1, 0), (_store.Count(), _store.TrashCount()));
    }

    // ---- Search: AC6 ----

    [TestMethod]
    [DataRow("天气", "title")]
    [DataRow("周末", "tag")]
    [DataRow("出门", "note")]
    [DataRow("广场", "text")]
    [DataRow("天气预报", "title")]
    [DataRow("出门前再", "note")]
    [DataRow("中心广场", "text")]
    [DataRow("雨", "tag")]
    [DataRow("weather", "title")]
    [DataRow("WEEKEND", "tag")]
    [DataRow("Umbrella", "note")]
    [DataRow("square", "text")]
    [DataRow("we", "title,tag")]
    [DataRow("没有", "")]
    [DataRow("nothing", "")]
    public void Search_FindsShortChineseAndEnglishWordsInEveryField(string word, string expected)
    {
        Add("text", "四", text: "地点在中心广场，名额 60 人 Main Square");
        Add("note", "三", note: "出门前再看一次 take an umbrella");
        Add("tag", "二", tags: "周末 小雨 weekend");
        Add("title", "天气预报更新 Weather");
        Assert.AreEqual(expected, string.Join(",", Found(word).Split(',').OrderByDescending(f => f)));
    }

    [TestMethod]
    public void Search_NeedsEveryWordInAnyField()
    {
        Add("1", "天气预报更新", "周末", "note one");
        Add("2", "天气预报更新", "工作日", "note two");
        Assert.AreEqual("1", Found("周末 预报更"));
        Assert.AreEqual("1", Found("天气\u3000周末"));
        Assert.AreEqual("2", Found("two 预报更 天气"));
        Assert.AreEqual("", Found("周末 two"));
        Assert.AreEqual("2,1", Found("天气"), "newest first");
        Assert.AreEqual("2,1", Found("  "));
    }

    [TestMethod]
    public void Search_TreatsSignsAsPlainText()
    {
        Add("percent", "涨幅 5% 左右");
        Add("under", "snake_case");
        Add("quote", "他说\"你好\"了 AND OR (x) *");
        Add("slash", @"C:\新建");
        Assert.AreEqual("percent", Found("5%"));
        Assert.AreEqual("percent", Found("%"));
        Assert.AreEqual("under", Found("_"));
        Assert.AreEqual("under", Found("e_c"));
        Assert.AreEqual("quote", Found("说\"你好"));
        Assert.AreEqual("quote", Found("AND"));
        Assert.AreEqual("quote", Found("(x)"));
        Assert.AreEqual("slash", Found(@"\"));
        foreach (var odd in new[] { "\"", "\"\"\"", "'; DROP TABLE favorites; --", "title:x", "NEAR(", "a\0b", "^", "😀", "😀😀😀" }) _search.Find(odd);
        Assert.AreEqual(4, _store.Count());
    }

    [TestMethod]
    public void Search_FollowsEdits()
    {
        var saved = Add("1", "天气预报更新", "周末");
        _store.Edit(saved.Id, "图书馆开放借阅", "地图", "");
        Assert.AreEqual("", Found("天气预报"));
        Assert.AreEqual("", Found("周末"));
        Assert.AreEqual("1", Found("图书馆 地图"));
    }

    [TestMethod]
    public void Search_StaysQuickWithManyFavorites()
    {
        _db.InTransaction(() =>
        {
            for (var i = 0; i < 5000; i++) _store.Save(new Uri($"https://a.test/{i}"), $"第 {i} 条 天气预报更新", null, new string('文', 300));
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.HasCount(5000, _search.Find("天气"));
        Assert.HasCount(1, _search.Find("4321 天气预报"));
        Assert.IsLessThan(1500, clock.ElapsedMilliseconds);
    }

    // ---- CSV: AC6 ----

    [TestMethod]
    public void Csv_ReadsBackExactly()
    {
        var account = new AccountStore(_db).Create("a.test", "主号");
        var second = Add("2", "带,逗号和\"引号\"", "天气 周末", "第一行\r\n第二行\n第三行", "选中的文字", account.Id);
        var first = Add("1", "中文 English 😀");
        _store.MoveToTrash(Add("3", "已删除").Id);
        var file = Path.Combine(_folder, "收藏.csv");
        FavoriteCsv.Write(file, Headers, _store.All(), f => f.AccountId == account.Id ? "主号" : "");

        var rows = CsvReader.Read(file);
        Assert.HasCount(3, rows);
        CollectionAssert.AreEqual(Headers, rows[0]);
        CollectionAssert.AreEqual(new[] { "中文 English 😀", "https://a.test/1", "", "", "", "a.test", "", Time(first) }, rows[1]);
        CollectionAssert.AreEqual(new[] { "带,逗号和\"引号\"", "https://a.test/2", "天气 周末", "第一行\r\n第二行\n第三行", "选中的文字", "a.test", "主号", Time(second) }, rows[2]);
        Assert.HasCount(2, Directory.GetFiles(_folder, "*.csv*").Concat(Directory.GetFiles(_folder, "omnideck.db")).ToArray(), "no temporary file is left");

        static string Time(Favorite f) => f.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
    }

    [TestMethod]
    [DataRow("=HYPERLINK(\"https://a.test\")")]
    [DataRow("+1")]
    [DataRow("-1")]
    [DataRow("@name")]
    public void Csv_NeverContainsFormulas(string title)
    {
        Add("1", title, note: title, text: title);
        var file = Path.Combine(_folder, "a.csv");
        FavoriteCsv.Write(file, Headers, _store.All(), _ => title);
        var row = CsvReader.Read(file)[1];
        foreach (var column in new[] { 0, 3, 4, 6 }) Assert.AreEqual("'" + title, row[column]);
    }

    [TestMethod]
    public void Csv_LeavesTheOldFileAloneWhenItCannotBeReplaced()
    {
        Add("1", "标题");
        var file = Path.Combine(_folder, "a.csv");
        File.WriteAllText(file, "old");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) // like Excel
        {
            var error = Assert.Throws<Exception>(() => FavoriteCsv.Write(file, Headers, _store.All(), _ => ""));
            Assert.IsTrue(error is IOException or UnauthorizedAccessException, error.GetType().Name);
            Assert.AreEqual("old", File.ReadAllText(file));
        }
        CollectionAssert.AreEqual(new[] { file }, Directory.GetFiles(_folder, "a.csv*"));
        Assert.Throws<IOException>(() => FavoriteCsv.Write(Path.Combine(_folder, "missing", "a.csv"), Headers, _store.All(), _ => ""));
        FavoriteCsv.Write(file, Headers, _store.All(), _ => "");
        Assert.HasCount(2, CsvReader.Read(file));
    }
}
