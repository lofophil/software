using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.Core.Data;
using OmniDeck.Core.Library;
using OmniDeck.Core.WeChat;
using OmniDeck.Tests.Assistant;
using OmniDeck.Tests.Columns;
using OmniDeck.Tests.Library;
using OmniDeck.Tests.Settings;

namespace OmniDeck.Tests.WeChat;

/// <summary>The buttons above WeChat, favourites without an address, and the web pages of WeChat. The clipboard, the company and all pages are stand-ins.</summary>
[TestClass]
public sealed class WeChatToolTests
{
    private const string Chat = "小林：周五三点在图书馆门口见\n小周：好的，我带地图";

    private sealed record Place(TestApp App, FakeAiService Service)
    {
        public WeChatDock Dock => App.Window.WeChat;
        public List<(string Text, string Company, string Sources)> Asked { get; } = [];
    }

    private static Task With(Func<Place, Task> test, bool agrees = true, bool hasService = true, params (string, string, string)[] columns) => Ui.Run(async () =>
    {
        using var service = new FakeAiService { Answer = AssistantTests.Answer };
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, columns.Length > 0 ? columns : [("a.omnideck.test", "甲", TestApp.A)]);
        var app = await TestApp.StartAsync(folder, ServePages);
        try
        {
            if (hasService) AssistantTests.SetUp(app.Services, service, "openai");
            var place = new Place(app, service);
            app.Window.Width = 1500;
            place.Dock.Open();
            place.Dock.Tools.Ask = dialog =>
            {
                place.Asked.Add((dialog.TextToSend.Text, dialog.CompanyText.Text, dialog.SourcesText.Text));
                dialog.Close();
                return agrees;
            };
            await test(place);
        }
        finally
        {
            await app.CloseAsync();
            Texts.Apply(Texts.DefaultLanguage);
        }
    });

    /// <summary>Answers the addresses of WeChat inside the test. Nothing reaches the internet.</summary>
    private static void ServePages(AppServices services) => services.Web.PageCreated += core =>
    {
        foreach (var host in new[] { "wx.qq.com", "filehelper.weixin.qq.com", "mp.weixin.qq.com" })
            core.AddWebResourceRequestedFilter($"https://{host}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (new Uri(e.Request.Uri).Host.EndsWith("omnideck.test")) return;
            e.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream(Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>本机替代页</title><p>本机替代页")), 200, "OK", "Content-Type: text/html; charset=utf-8");
        };
    };

    private static async Task Press(Place place, Button button, string? copied)
    {
        place.App.System.Clipboard = copied;
        var reads = place.App.System.ClipboardReads;
        Ui.Click(button);
        await Ui.Until(() => place.App.System.ClipboardReads > reads, "clipboard");
        await Task.Delay(50);
        Assert.AreEqual(reads + 1, place.App.System.ClipboardReads, "read once for each click");
    }

    private static void LogIsClean(TestApp app)
    {
        app.Services.Log.Write("test-was-here"); // the file is only made with the first entry
        var log = File.ReadAllText(app.Services.Log.CurrentFile);
        StringAssert.Contains(log, "test-was-here");
        foreach (var secret in new[] { "小林", "图书馆", "地图", "见", "mp.weixin", "omnideck.test", FakeAiService.Key }) Assert.DoesNotContain(secret, log);
    }

    // ---- Sending to a company ----

    [TestMethod]
    public Task Clipboard_IsNeverReadWithoutAClick() => With(async place =>
    {
        await Task.Delay(2500);
        Assert.AreEqual(0, place.App.System.ClipboardReads);
    });

    [TestMethod]
    public Task NothingIsSent_BeforeTheUserAgrees() => With(async place =>
    {
        var panel = place.Dock.Panel;
        foreach (var button in new[] { panel.TranslateButton, panel.SummarizeButton, panel.TrendsButton }) await Press(place, button, Chat);
        await Task.Delay(300);
        Assert.HasCount(3, place.Asked);
        foreach (var (text, company, _) in place.Asked)
        {
            Assert.AreEqual(Chat, text.Replace("\r\n", "\n"));
            StringAssert.Contains(company, "OpenAI");
            StringAssert.Contains(company, "model-openai");
        }
        Assert.IsEmpty(place.Service.Requests);
        Assert.IsFalse(place.App.Window.Assistant.IsOpen || place.App.Window.Trends.IsOpen);
        LogIsClean(place.App);
    }, agrees: false);

    [TestMethod]
    public Task Translate_ShowsTheAnswerAndSavesItAsFromWeChat() => With(async place =>
    {
        await Press(place, place.Dock.Panel.TranslateButton, Chat);
        var page = place.App.Window.Assistant.Panel.Translate;
        await Ui.Until(() => page.After.IsVisible, "translation");
        StringAssert.Contains(AssistantRuleTests.Asked(place.Service.Requests.Single()).Text, "图书馆门口见");
        place.App.Window.UpdateLayout();
        Shots.Save(place.App.Window, "wechat-translated");
        Ui.Click(page.SaveButton);
        var saved = FavoriteService.Of(place.App.Services).Store.All().Single();
        Assert.AreEqual(("wechat", "", "小林：周五三点在图书馆门口见"), (saved.Site, saved.Url, saved.Title));
        StringAssert.Contains(saved.Note, "要是早知道会下雨");
        LogIsClean(place.App);
    });

    [TestMethod]
    public Task Summarize_ShowsTheAnswer() => With(async place =>
    {
        await Press(place, place.Dock.Panel.SummarizeButton, Chat);
        var ask = place.App.Window.Assistant.Panel.Ask;
        await Ui.Until(() => ask.Answers is [{ HasText: true }], "summary");
        await Task.Delay(500);
        Assert.HasCount(1, place.Service.Requests, "one text, one request: no search, no diagrams");
        place.App.Window.UpdateLayout();
        Shots.Save(place.App.Window, "wechat-summary");
        LogIsClean(place.App);
    });

    [TestMethod]
    public Task Trends_TextJoinsTheSourcesThatAreThere() => With(async place =>
    {
        var trends = place.App.Window.Trends;
        await Press(place, place.Dock.Panel.TrendsButton, Chat);
        await Ui.Until(() => trends.IsOpen && trends.Panel.Rows.Count > 0 && !trends.Panel.IsWorking, "diagrams");
        Assert.HasCount(1, trends.Panel.SourceNames);
        StringAssert.StartsWith(trends.Panel.SourceNames[0], "微信 · ");
        await Press(place, place.Dock.Panel.TrendsButton, "小周：改到四点");
        await Ui.Until(() => trends.Panel.SourceNames.Count == 2 && !trends.Panel.IsWorking, "second source");
        Assert.AreEqual("", place.Asked[0].Sources);
        StringAssert.Contains(place.Asked[1].Sources, trends.Panel.SourceNames[0], "the user is told what goes along");
        var sent = AssistantRuleTests.Asked(place.Service.Requests[^1]).Text;
        StringAssert.Contains(sent, "图书馆门口见");
        StringAssert.Contains(sent, "改到四点");
        LogIsClean(place.App);
    });

    [TestMethod]
    public Task SendWindow_ShowsTextAndCompanyAndCanBeEdited() => With(place =>
    {
        var window = place.App.Window;
        var dialog = new SendWindow(window, "WeChat.Send.Trends", new string('长', 50) + Chat, 60, ["X", "微博"]) { ShowActivated = false };
        dialog.Show();
        Assert.AreEqual(60, dialog.TextToSend.Text.Length);
        Assert.IsTrue(dialog.LengthText.IsVisible && dialog.SourcesText.IsVisible && dialog.ConfirmButton.IsEnabled);
        Shots.Save(dialog, "wechat-send");
        dialog.TextToSend.Text = " ";
        Assert.IsFalse(dialog.ConfirmButton.IsEnabled, "nothing to send");
        dialog.TextToSend.Text = " 删去了名字 ";
        Assert.AreEqual("删去了名字", dialog.FinalText);
        dialog.Close();
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task SendWindow_WithoutACompanyCannotSend() => With(async place =>
    {
        await Press(place, place.Dock.Panel.SummarizeButton, Chat);
        Assert.IsEmpty(place.Service.Requests);
        var dialog = new SendWindow(place.App.Window, "WeChat.Send.Summarize", Chat, 100, []) { ShowActivated = false };
        dialog.Show();
        Assert.IsTrue(!dialog.ConfirmButton.IsEnabled && dialog.SetupButton.IsVisible);
        dialog.Close();
    }, hasService: false);

    [TestMethod]
    public Task NothingCopied_IsSaid() => With(async place =>
    {
        var panel = place.Dock.Panel;
        foreach (var button in new[] { panel.TranslateButton, panel.SummarizeButton, panel.SaveButton, panel.TrendsButton, panel.OpenButton })
            foreach (var nothing in new[] { null, " \r\n" })
            {
                await Press(place, button, nothing);
                StringAssert.StartsWith(panel.Hint, "剪贴板中没有文字");
            }
        Assert.IsEmpty(place.Asked);
        Assert.IsEmpty(FavoriteService.Of(place.App.Services).Store.All());
        Preferences.Of(place.App.Services).SetLanguage("en-US");
        Assert.DoesNotMatchRegex("[一-鿿]", panel.Hint, "the hint follows the language");
    });

    // ---- Links ----

    [TestMethod]
    public Task Link_OpensInAnOrdinaryColumn() => With(async place =>
    {
        var (app, panel) = (place.App, place.Dock.Panel);
        await Press(place, panel.OpenButton, "看看 http://b.omnideck.test/ 和这个 https://b.omnideck.test/index.html");
        await Ui.Until(() => app.Deck.Views.Count == 2, "new column");
        await app.Ready(app.Deck.Views[1]);
        Assert.AreEqual(TestApp.B, app.Deck.Views[1].CurrentUrl);
        await Press(place, panel.OpenButton, "https://mp.weixin.qq.com/s/one https://mp.weixin.qq.com/s/two");
        await Ui.Until(() => app.Deck.Views.Count == 3, "article");
        await Ui.Until(() => app.Deck.Current!.CurrentUrl == "https://mp.weixin.qq.com/s/one", "the first of the two");
        StringAssert.Contains(panel.Hint, "2 个链接");
        await Press(place, panel.OpenButton, "没有链接 http://b.omnideck.test/");
        StringAssert.StartsWith(panel.Hint, "复制的内容中没有");
        Assert.HasCount(3, app.Deck.Views);
        Assert.IsEmpty(app.System.Opened);
        LogIsClean(app);
    });

    // ---- Favourites ----

    [TestMethod]
    public Task Favorite_WithoutAnAddressDoesWhatOthersDo() => With(async place =>
    {
        var (app, favorites) = (place.App, FavoriteService.Of(place.App.Services));
        favorites.Store.Save(new Uri("https://x.com/old/1"), "旧的收藏", null);
        await Press(place, place.Dock.Panel.SaveButton, Chat);
        Assert.IsTrue(favorites.Popup.IsOpen, "tags and a note are offered");
        (favorites.Popup.TagsBox.Text, favorites.Popup.NoteBox.Text) = ("约会 周五", "记得带伞");
        Ui.Click(favorites.Popup.DoneButton);
        await Press(place, place.Dock.Panel.SaveButton, Chat);
        favorites.Popup.IsOpen = false;
        Assert.AreEqual(2, favorites.Store.Count(), "the same text twice is one favourite");
        var saved = favorites.Store.All()[0];
        Assert.AreEqual(("wechat", "", "小林：周五三点在图书馆门口见", "约会 周五", "记得带伞"), (saved.Site, saved.Url, saved.Title, saved.Tags, saved.Note));
        StringAssert.Contains(saved.Text, "我带地图");
        foreach (var word in new[] { "地图", "带伞", "周五" }) Assert.AreEqual(saved.Id, favorites.Search.Find(word).Single().Id, word);

        app.Window.Favorites.Toggle();
        var panel = app.Window.Favorites.Panel;
        panel.List.SelectedIndex = 0;
        app.Window.UpdateLayout();
        var row = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0);
        Assert.IsFalse(Ui.Find<Button>(row).Single(b => b.Name == "OpenButton").IsVisible, "there is no page to open");
        Assert.IsTrue(Ui.Find<Button>(row).Single(b => b.Name == "EditButton").IsVisible);
        Shots.Save(app.Window, "wechat-favorite");
        await favorites.OpenAsync(saved, app.Deck);
        Assert.HasCount(1, app.Deck.Views);
        Assert.IsEmpty(app.System.Opened);

        var edit = new EditFavoriteWindow(saved) { Owner = app.Window, ShowActivated = false };
        edit.Show();
        Shots.Save(edit, "wechat-favorite-edit");
        edit.Close();
        favorites.Edit(saved, "周五见面", "约会", "");
        Assert.AreEqual(("周五见面", "约会", ""), Words(favorites.Store.Get(saved.Id)!));
        favorites.MoveToTrash(saved);
        Assert.AreEqual((1, 1), (favorites.Store.Count(), favorites.Store.TrashCount()));
        favorites.Restore(saved);
        Assert.AreEqual(("周五见面", "约会", ""), Words(favorites.Store.Get(saved.Id)!));

        var file = Path.Combine(TestApp.NewFolder(), "收藏.csv");
        Assert.AreEqual(2, favorites.Export(file));
        var rows = CsvReader.Read(file);
        CollectionAssert.AreEqual(new[] { "周五见面", "", "约会", "", saved.Text, "微信", "" }, rows[1][..7]);
        Assert.AreEqual("旧的收藏", rows[2][0]);
        LogIsClean(app);
    });

    private static (string, string, string) Words(Favorite f) => (f.Title, f.Tags, f.Note);

    [TestMethod]
    public Task Favorite_LinkKeepsItsAddress() => With(async place =>
    {
        var favorites = FavoriteService.Of(place.App.Services);
        await Press(place, place.Dock.Panel.SaveButton, " https://b.omnideck.test/index.html ");
        favorites.Popup.IsOpen = false;
        var saved = favorites.Store.All().Single();
        Assert.AreEqual(("wechat", TestApp.B, ""), (saved.Site, saved.Url, saved.Text));
        await favorites.OpenAsync(saved, place.App.Deck);
        Assert.AreEqual("b.omnideck.test", place.App.Deck.Views[1].Account.Site, "it opens where it leads to");
        await Press(place, place.Dock.Panel.SaveButton, "https://accounts.google.com/signin?code=1");
        StringAssert.StartsWith(place.Dock.Panel.Hint, "登录链接不能收藏");
        Assert.AreEqual(1, favorites.Store.Count());
    });

    // ---- The web pages ----

    [TestMethod]
    public Task WebColumns_StayAndOfferDocking() => With(async place =>
    {
        var views = place.App.Deck.Views;
        place.Dock.Collapse();
        place.App.Window.UpdateLayout();
        Assert.AreEqual("微信 · 主号", ((TextBlock)views[0].FindName("TitleText")).Text);
        Assert.AreEqual("微信文件传输助手 · 主号", ((TextBlock)views[1].FindName("TitleText")).Text);
        Assert.IsTrue(views[0].NoteHost.IsVisible && views[1].NoteHost.IsVisible && !views[2].NoteHost.IsVisible);
        Assert.IsNull(views[1].DockInsteadButton);
        await Task.Delay(300);
        Shots.Screen(place.App.Window, "wechat-web");
        Ui.Click(views[0].DockInsteadButton!);
        Assert.IsTrue(place.Dock.IsOpen);
        Assert.HasCount(3, views, "the column stays");
    }, columns: [("wechat", "主号", "https://wx.qq.com/"), ("wechat", "主号", WeChatPages.FileHelper), ("a.omnideck.test", "甲", TestApp.A)]);

    [TestMethod]
    public Task AddColumn_WeChatIsDockedUnlessTheWebIsChosen() => With(place =>
    {
        var model = new AddColumnModel(place.App.Services.Accounts, Texts.Get, Texts.SiteName);
        Assert.IsFalse(model.CanDock || model.Docks);
        Assert.AreEqual("微信,微信文件传输助手", string.Join(',', model.Choices.Where(c => c.Site == "wechat").Select(c => c.Name)));
        model.Choice = model.Choices.Single(c => c.Name == "微信");
        Assert.IsTrue(model is { CanDock: true, Docks: true, AddsColumn: false, CanAdd: true });
        Assert.ThrowsExactly<InvalidOperationException>(() => model.Commit());
        Show("wechat-add");
        model.AddsColumn = true;
        Assert.IsTrue(model is { Docks: false, CanAdd: true, CanSignInFirst: true });
        Assert.AreEqual("https://wx.qq.com/", model.Commit().Url.AbsoluteUri);
        model = new AddColumnModel(place.App.Services.Accounts, Texts.Get, Texts.SiteName); // the one before has done its work
        model.Choice = model.Choices.Single(c => c.Name == "微信");
        model.AddsColumn = true;
        Show("wechat-add-web");
        model.Choice = model.Choices.Single(c => c.Name == "微信文件传输助手");
        Assert.IsTrue(model is { CanDock: false, Docks: false, IsFileHelper: true, CanSignInFirst: false });
        Assert.AreEqual(WeChatPages.FileHelper, model.Commit().Url.AbsoluteUri);
        Show("wechat-add-files");
        return Task.CompletedTask;

        void Show(string name)
        {
            var dialog = new AddColumnWindow(model) { Owner = place.App.Window, ShowActivated = false };
            dialog.Show();
            Shots.Save(dialog, name);
            dialog.Close();
        }
    });

    /// <summary>Reads what is on the clipboard of this computer, but neither shows, keeps nor changes it.</summary>
    [TestMethod]
    public async Task Clipboard_RealReadingEndsInTime() => await new SystemActions().ReadTextAsync().WaitAsync(TimeSpan.FromSeconds(4));

    // ---- Dialogs ----

    /// <summary>A dialog, the settings and the popup of a favourite must lie in front of WeChat, also when another program is in front of all.</summary>
    [TestMethod]
    public Task Dialogs_LieInFrontOfWeChat() => WeChatDockTests.With(async (app, standIn) =>
    {
        foreach (var dialog in new Window[] { new SettingsWindow(app.Services), new ClearAccountWindow("甲"), new SendWindow(app.Window, "WeChat.Send.Summarize", Chat, 100, []) })
        {
            (dialog.Owner, dialog.ShowActivated) = (app.Window, false);
            dialog.Show();
            var (front, own) = (new WindowInteropHelper(dialog).Handle, new WindowInteropHelper(app.Window).Handle);
            Native.SendToBack(standIn.Window);
            await Ui.Until(() => Native.IsRightBehind(standIn.Window, front) && Native.IsRightBehind(own, standIn.Window), $"{dialog.GetType().Name} in front", 2);
            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(100);
                Assert.IsTrue(Native.IsRightBehind(standIn.Window, front), "it stays there");
            }
            // What a click on the dialog does. OmniDeck comes along and must not cover the docked window even for a moment.
            OtherWindow.RaiseOwn(front);
            Assert.IsTrue(Native.IsRightBehind(own, standIn.Window), "not covered");
            // Windows itself never puts a dialog behind its window, but other programs and our own steps can.
            OtherWindow.PutOwnBehind(front, own);
            await Ui.Until(() => Native.IsRightBehind(standIn.Window, front) && Native.IsRightBehind(own, standIn.Window), $"{dialog.GetType().Name} in front again", 2);
            dialog.Close();
        }
        await Ui.Until(() => Native.IsRightBehind(new WindowInteropHelper(app.Window).Handle, standIn.Window), "together again", 2);
    });
}
