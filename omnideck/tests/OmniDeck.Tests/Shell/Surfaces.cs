using System.IO;
using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Columns;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Assistant;
using OmniDeck.Tests.Columns;
using OmniDeck.Tests.Settings;

namespace OmniDeck.Tests.Shell;

/// <summary>Shows every window, dialog, panel and menu of the app one after another, for checks that apply to all of them.</summary>
internal static class Surfaces
{
    public const string Workspace = "工作台", OtherWorkspace = "另一个", Account = "主要账号", Title = "示例收藏";

    public static string Seed()
    {
        var folder = TestApp.NewFolder();
        using var services = new AppServices(new DataPaths(folder));
        var first = services.Columns.AddWorkspace(Workspace);
        services.Columns.AddWorkspace(OtherWorkspace);
        foreach (var site in new[] { "a.omnideck.test", "b.omnideck.test" })
            services.Columns.Add(first, services.Accounts.Create(site, Account).Id, $"https://{site}/index.html");
        services.Accounts.Create("x", Account); // the dialog "add column" offers it
        return folder;
    }

    /// <param name="check">Gets a name for messages and the element that contains everything to check.</param>
    public static async Task ForEach(TestApp app, Func<string, FrameworkElement, Task> check)
    {
        var (favorites, window, deck) = (FavoriteService.Of(app.Services), app.Window, app.Deck);
        var manager = WorkspaceManager.Of(app.Services);
        foreach (var number in new[] { 1, 2 })
        {
            var saved = favorites.Store.Save(new Uri($"https://x.com/sample/{number}"), Title + number, null, "引用的一段文字，用来检查颜色。");
            favorites.Edit(saved, Title + number, "标签 周末", "备注的内容");
        }
        var favorite = favorites.Store.All()[0];
        var panel = window.Favorites.Panel;

        app.Services.Network().PageSawNoNetwork();
        deck.Views[0].ShowMessage(new FailureView("Failure.CannotOpen", "Failure.NoServer", () => { }, () => { }));
        await check("failed page and offline bar", window);

        window.Favorites.Toggle();
        panel.List.SelectedIndex = 0;
        await check("favourites", window);
        panel.AskFile = _ => Path.Combine(TestApp.NewFolder(), "a.csv");
        Ui.Click(panel.ExportButton);
        panel.SearchBox.Text = "没有的";
        await Ui.Until(() => panel.Shown.Count == 0, "no match");
        await check("favourites without a match", window);
        panel.SearchBox.Clear();
        favorites.MoveToTrash(favorite);
        panel.TrashTab.IsChecked = true;
        await check("recycle bin", window);
        await WithWindow(DeleteForeverWindow.ForOne(favorite));
        await WithWindow(DeleteForeverWindow.ForAll(1));
        favorites.EmptyTrash();
        await check("empty recycle bin", window);
        window.Favorites.Toggle();

        await WithAssistant();

        await WithWindow(new SettingsWindow(app.Services) { Height = 1000 });
        var services = new SettingsWindow(app.Services) { Height = 1000 };
        services.ShowAi();
        services.Ai.KeyBox.Password = "不是密钥";
        services.Ai.AddressBox.Text = "http://api.example.com";
        await services.Ai.CheckAsync(); // both fields complain, and nothing is sent
        await WithWindow(services);
        await WithWeChat();
        foreach (var chosen in new[] { "", "custom", "wechat", "files" })
        {
            var model = new AddColumnModel(app.Services.Accounts, Texts.Get);
            if (chosen == "custom")
            {
                model.Choice = model.Choices[^1];
                (model.UrlText, model.UseNew, model.NewName) = ("ftp://example.com/", true, "");
            }
            else if (chosen.Length > 0) model.Choice = model.Choices.First(c => c.Site == "wechat" && c.Url is null == (chosen == "wechat"));
            await WithWindow(new AddColumnWindow(model));
        }
        await WithWindow(new ClearAccountWindow("X · " + Account));
        await WithWindow(new DeleteWorkspaceWindow(Workspace));
        await WithWindow(new WorkspaceNameWindow("Workspace.RenameTitle", "Workspace.Rename", Workspace, _ => WorkspaceNameProblem.Used));
        await WithWindow(new EditFavoriteWindow(favorite));

        var popup = new FavoritePopup(favorites) { StaysOpen = true };
        popup.Show(deck.Views[1], favorites.Store.All()[0]);
        await Task.Delay(700); // it takes the keyboard for some moments
        await check("just saved", (FrameworkElement)popup.Child);
        popup.IsOpen = false;
        await WithMenu("column menu", deck.Views[0].BuildMenu());
        var rail = Ui.Find<WorkspaceRail>(window).Single();
        await WithMenu("workspace menu", rail.BuildMenu(((IEnumerable<RailItem>)rail.Items.ItemsSource).Last()));

        await manager.ShowNumberAsync(2, window);
        await check("empty workspace", window);
        await manager.ShowNumberAsync(1, window);

        async Task WithAssistant()
        {
            using var service = new FakeAiService
            {
                Answer = r => AssistantRuleTests.Asked(r).Instructions.Contains("b.omnideck.test") ? (503, "", null) : AssistantTests.Answer(r),
            };
            deck.Views[0].ShowMessage(null);
            window.Trends.Toggle();
            await check("trends before the first question", window);
            window.Assistant.Toggle();
            var assistant = window.Assistant.Panel;
            await assistant.Ask.SummarizeAsync();
            await check("assistant without a service", window);
            AssistantTests.SetUp(app.Services, service, "openai");
            window.UpdateLayout();
            foreach (var row in assistant.Ask.Rows) row.IsChecked = true;
            assistant.Ask.QuestionBox.Text = "明天会下雨吗？";
            await assistant.Ask.SummarizeAsync();
            Assert.AreEqual((true, true), (assistant.Ask.Answers[0].HasText, assistant.Ask.Answers[1].IsProblem));
            await check("answers", window);
            await window.Assistant.TranslateAsync("Had I known it would rain.", null);
            await check("translation", window);

            var trends = window.Trends.Panel;
            await Ui.Until(() => trends.Rows.Count > 0 && !trends.IsWorking, "diagrams");
            window.Trends.Toggle();
            await check("trends", window);
            trends.TimePage.ScrollToEnd();
            await check("time line", window);
            trends.NetworkTab.IsChecked = true;
            await check("network", window);
            trends.Network.Nodes[0].IsChecked = true;
            await check("chosen node", window);
            service.Answer = _ => (503, "", null);
            await assistant.Ask.SummarizeAsync(); // fails, so the diagrams stay
            service.Answer = r => AssistantRuleTests.IsMap(r) ? (503, "", null) : AssistantTests.Answer(r);
            await assistant.Ask.SummarizeAsync();
            await Ui.Until(() => trends.RetryButton.IsVisible, "failed diagrams");
            await check("failed diagrams", window);
            window.Trends.Toggle();
        }

        // Without any WeChat, so these are the explanations and the buttons above it. What lies there otherwise belongs to another program.
        async Task WithWeChat()
        {
            var dock = window.WeChat;
            dock.Open();
            await check("place for WeChat", window);
            dock.Panel.ShowHint(() => Texts.Get("WeChat.NothingCopied"), isProblem: true);
            await check("problem above WeChat", window);
            var found = new WeChatWindow(IntPtr.Zero, 0, DateTime.Now);
            dock.Panel.ShowMessage(() => Texts.Format("WeChat.Several", 2), () => Texts.Get("WeChat.Several.Text"), canDock: false);
            dock.Panel.ShowChoices([new(found, Texts.Format("WeChat.Choice", 1, 957, 648, "09:00")), new(found, Texts.Format("WeChat.Choice", 2, 800, 600, "09:05"))]);
            await check("several WeChat windows", window);
            await dock.UndockAsync();
            await WithWindow(new SendWindow(window, "WeChat.Send.Trends", "一段文字。", 1000, ["X"]));
            await WithWindow(new EditFavoriteWindow(favorites.Store.SaveText("wechat", Title, "没有网址的一段文字。")));
            favorites.MoveToTrash(favorites.Store.All()[0]);
            favorites.EmptyTrash();
        }

        async Task WithWindow(Window dialog)
        {
            (dialog.Owner, dialog.ShowActivated) = (window, false);
            dialog.Show();
            await check(dialog.GetType().Name, dialog);
            dialog.Close();
        }

        async Task WithMenu(string name, ContextMenu menu)
        {
            menu.PlacementTarget = deck;
            // A menu closes by itself when another program comes to the front, for example another group of tests.
            for (var attempt = 1; ; attempt++)
            {
                menu.IsOpen = true;
                await Task.Delay(500); // it fades in
                try
                {
                    await check(name, menu);
                    break;
                }
                catch (Exception) when (!menu.IsOpen && attempt < 5)
                {
                }
            }
            menu.IsOpen = false;
        }
    }
}
