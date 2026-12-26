using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Settings;

/// <summary>The part "AI services" of the real settings window, with a service on this computer.</summary>
[TestClass]
public sealed class AiPanelTests
{
    private const string Key = FakeAiService.Key;

    private sealed record Place(AppServices Services, AiPanel Panel, SettingsWindow Window, AiSettings Saved, FakeAiService Service);

    private static Task With(Func<Place, Task> test) => Ui.Run(async () =>
    {
        using var service = new FakeAiService();
        using var services = new AppServices(new DataPaths(TestApp.NewFolder())) { System = new FakeSystem() };
        Texts.Apply("zh-CN");
        var window = Open(services);
        try
        {
            await test(new Place(services, window.Ai, window, AiAccess.Of(services).Settings, service));
        }
        finally
        {
            window.Close();
            Texts.Apply("zh-CN");
            ThemeSwitch.ShowWindows(dark: false);
            // WPF may still have to tell the window that it was loaded, and then the window reads the database, which is closed next.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    });

    private static SettingsWindow Open(AppServices services)
    {
        var window = new SettingsWindow(services) { ShowActivated = false };
        window.Show();
        Assert.IsFalse(window.Ai.IsVisible, "the basic settings come first");
        window.ShowAi();
        window.UpdateLayout();
        Assert.IsTrue(window.Ai.IsVisible && !window.TraySwitch.IsVisible);
        return window;
    }

    private static AiProvider Provider(string id) => AiProviders.Find(id)!;

    private static void Choose(AiPanel panel, string id)
    {
        panel.Providers.SelectedItem = panel.Providers.Items.Cast<AiRow>().Single(r => r.Provider.Id == id);
        panel.UpdateLayout();
        Assert.AreEqual((id, AiAccess.NameOf(Provider(id))), (((AiRow)panel.Providers.SelectedItem).Provider.Id, panel.NameText.Text), "both sides show the same service");
    }

    private static string StateOf(AiPanel panel, string id) => panel.Providers.Items.Cast<AiRow>().Single(r => r.Provider.Id == id).State;

    private static List<string> Saved(AppServices services) =>
        services.Db.Query("SELECT key FROM settings WHERE key LIKE 'ai.%' AND value<>'' ORDER BY key", r => r.GetString(0));

    [TestMethod]
    public Task Opening_SavesNothingAndContactsNobody() => With(async place =>
    {
        place.Saved.TrySetAddress(Provider("openai"), place.Service.Address);
        place.Saved.SetKey(Provider("openai"), Key);
        place.Window.Close();
        var before = Saved(place.Services);
        var window = Open(place.Services);
        foreach (var provider in AiProviders.All) Choose(window.Ai, provider.Id);
        await Task.Delay(300);
        window.Close();
        CollectionAssert.AreEqual(before, Saved(place.Services));
        Assert.IsEmpty(place.Service.Requests);
    });

    /// <summary>The whole way of a user: key, check, model, check again.</summary>
    [TestMethod]
    public Task Check_LeadsFromTheKeyToAWorkingService() => With(async place =>
    {
        var panel = place.Panel;
        Assert.AreEqual("未设置", StateOf(panel, "deepseek"));
        Choose(panel, "deepseek");
        Assert.AreEqual("https://api.deepseek.com", panel.AddressBox.Text);
        await panel.CheckAsync();
        Assert.AreEqual("请先填写 API 密钥。", panel.ResultText.Text);

        panel.AddressBox.Text = place.Service.Address;
        panel.KeyBox.Password = Key;
        await panel.CheckAsync();
        Assert.AreEqual("密钥可以使用，找到 2 个模型。请选择一个模型，再检查一次。", panel.ResultText.Text);
        Assert.AreEqual("", panel.KeyBox.Password, "a saved key is not shown again");
        Assert.AreEqual("还没有选择模型", StateOf(panel, "deepseek"));
        Assert.HasCount(1, place.Service.Requests, "no question without a model");
        CollectionAssert.AreEqual(new[] { "new-model", "old-model" }, panel.ModelBox.Items.Cast<string>().ToArray());

        panel.ModelBox.SelectedIndex = 0;
        Assert.AreEqual("new-model", place.Saved.Model(Provider("deepseek")));
        Assert.AreEqual(Visibility.Collapsed, panel.ResultText.Visibility, "the old result is out of date");
        await panel.CheckAsync();
        Assert.AreEqual("可以使用，new-model 已经回答。", panel.ResultText.Text);
        Assert.AreEqual("已设置 · 默认", StateOf(panel, "deepseek"));
        Assert.AreEqual("new-model", panel.ModelBox.Text);
        Assert.IsTrue(place.Service.Requests.All(r => r.Authorization == "Bearer " + Key));
        Shots.Save(place.Window, "settings-ai");
        Preferences.Of(place.Services).SetTheme(AppTheme.Dark);
        Preferences.Of(place.Services).SetLanguage("en-US");
        Assert.AreEqual("Ready to use. new-model has answered.", panel.ResultText.Text);
        Shots.Save(place.Window, "settings-ai-dark");
        Assert.IsFalse(File.Exists(place.Services.Log.CurrentFile));
    });

    [TestMethod]
    public Task Check_SaysWhatIsWrongAndLogsNoSecret() => With(async place =>
    {
        var panel = place.Panel;
        Choose(panel, "openai");
        panel.AddressBox.Text = place.Service.Address;
        panel.KeyBox.Password = Key;
        panel.ModelBox.Text = "wrong-model";
        place.Service.Answer = r => r.Method == "GET" ? FakeAiService.OpenAi(r) : (404, """{"error":{"message":"No such model"}}""", null);
        await panel.CheckAsync();
        Assert.AreEqual("找不到这个模型或接口地址。（错误 404）\r\n对方的说明：No such model", panel.ResultText.Text);
        Assert.IsTrue(panel.CheckButton.IsEnabled);

        place.Service.Answer = _ => (401, "{}", null);
        await panel.CheckAsync();
        Assert.AreEqual("密钥不对或已经失效。（错误 401）", panel.ResultText.Text);
        var log = File.ReadAllText(place.Services.Log.CurrentFile);
        StringAssert.Contains(log, "ai-check-failed");
        foreach (var secret in new[] { Key, "No such model", "localhost", "wrong-model" }) Assert.DoesNotContain(secret, log);
    });

    [TestMethod]
    public Task Service_WithoutAListTakesATypedModel() => With(async place =>
    {
        var panel = place.Panel;
        Choose(panel, AiProviders.CustomId);
        Assert.AreEqual(Visibility.Collapsed, panel.KeyPageText.Visibility);
        await panel.CheckAsync();
        Assert.AreEqual("请先填写接口地址。", panel.ResultText.Text);
        place.Service.Answer = r => r.Method == "GET" ? (404, "", null) : FakeAiService.OpenAi(r);
        panel.AddressBox.Text = place.Service.Address + "/chat/completions";
        await panel.CheckAsync();
        Assert.AreEqual("这个服务没有提供模型列表。请输入模型名称，再检查一次。", panel.ResultText.Text);
        Assert.AreEqual(place.Service.Address, panel.AddressBox.Text);
        panel.ModelBox.Text = "typed-model";
        await panel.CheckAsync();
        Assert.AreEqual("可以使用，typed-model 已经回答。", panel.ResultText.Text);
    });

    [TestMethod]
    public Task Fields_RefuseWhatCannotWork() => With(async place =>
    {
        var panel = place.Panel;
        Choose(panel, "openai");
        panel.KeyBox.Password = "这不是密钥";
        panel.AddressBox.Text = "http://api.example.com";
        await panel.CheckAsync();
        Assert.StartsWith("密钥中只能有", panel.KeyNote.Text);
        Assert.StartsWith("地址不能用", panel.AddressNote.Text);
        Assert.IsEmpty(Saved(place.Services));
        Choose(panel, "gemini");
        Assert.AreEqual("", panel.KeyBox.Password, "it must not end up at another company");
        Assert.StartsWith("密钥由 Windows 加密", panel.KeyNote.Text);
        Assert.StartsWith("一般不用改", panel.AddressNote.Text);
    });

    [TestMethod]
    public Task Several_AreKeptApartAndOneIsTheDefault() => With(async place =>
    {
        var panel = place.Panel;
        foreach (var id in new[] { "openai", "anthropic" })
        {
            Choose(panel, id);
            panel.KeyBox.Password = Key + id;
            panel.ModelBox.Text = "model-" + id;
        }
        Choose(panel, "deepseek"); // leaving a service saves it
        Assert.AreEqual((Key + "openai", Key + "anthropic"),
            (place.Saved.Connect(Provider("openai"))!.Key, place.Saved.Connect(Provider("anthropic"))!.Key));
        Assert.AreEqual(("已设置 · 默认", "已设置", "未设置"), (StateOf(panel, "openai"), StateOf(panel, "anthropic"), StateOf(panel, "deepseek")));
        Assert.AreEqual(Visibility.Collapsed, panel.DefaultButton.Visibility);

        Choose(panel, "anthropic");
        Assert.AreEqual("model-anthropic", panel.ModelBox.Text);
        Ui.Click(panel.DefaultButton);
        Assert.AreEqual(("已设置", "已设置 · 默认"), (StateOf(panel, "openai"), StateOf(panel, "anthropic")));
        Assert.AreEqual(Visibility.Collapsed, panel.DefaultButton.Visibility);

        panel.RemoveKeyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, panel.RemoveKeyButton));
        Assert.AreEqual(("已设置 · 默认", "未设置"), (StateOf(panel, "openai"), StateOf(panel, "anthropic")));
        Assert.AreEqual(Visibility.Collapsed, panel.RemoveKeyButton.Visibility);
        Assert.IsEmpty(place.Service.Requests);
        await Task.Yield();
    });

    /// <summary>In its usual size, both pages show everything without scrolling, in both languages and with a long message.</summary>
    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task Pages_FitIntoTheWindow(string language) => With(async place =>
    {
        Preferences.Of(place.Services).SetLanguage(language);
        var panel = place.Panel;
        Choose(panel, "openai");
        panel.AddressBox.Text = place.Service.Address;
        panel.KeyBox.Password = Key;
        place.Service.Answer = _ => (400, $$$"""{"error":{"message":"{{{string.Join(' ', Enumerable.Repeat("explanation", 24))}}}"}}""", null);
        await panel.CheckAsync();
        foreach (var page in new[] { place.Window.AiButton, place.Window.BasicButton })
        {
            Ui.Click(page);
            place.Window.UpdateLayout();
            var scroll = Ui.Find<ScrollViewer>(place.Window).Where(s => s.IsVisible).MaxBy(s => s.ActualHeight)!;
            Assert.IsLessThanOrEqualTo(0, scroll.ScrollableHeight, $"{page.Name} {language}");
        }
    });

    [TestMethod]
    public Task Closing_SavesTheKeyThatWasJustEntered() => With(place =>
    {
        Choose(place.Panel, "deepseek");
        place.Panel.KeyBox.Password = Key;
        place.Window.Close();
        Assert.AreEqual(AiKeyState.Saved, place.Saved.KeyState(Provider("deepseek")));
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Check_EndsQuietlyWhenAnotherServiceIsChosen() => With(async place =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        var panel = place.Panel;
        Choose(panel, "openai");
        panel.AddressBox.Text = place.Service.Address;
        panel.KeyBox.Password = Key;
        var check = panel.CheckAsync();
        Assert.IsFalse(panel.CheckButton.IsEnabled);
        Assert.AreEqual("正在检查…", panel.ResultText.Text);
        await Ui.Until(() => place.Service.Requests.Length == 1, "request");
        Choose(panel, "deepseek");
        await check.WaitAsync(TimeSpan.FromSeconds(5));
        gate.SetResult();
        Assert.AreEqual(Visibility.Collapsed, panel.ResultText.Visibility);
        Assert.IsTrue(panel.CheckButton.IsEnabled);
        Assert.IsNull(panel.ModelBox.ItemsSource);
        Assert.IsFalse(File.Exists(place.Services.Log.CurrentFile), "nothing went wrong");
    });

    [TestMethod]
    public Task Language_ChangesNamesStatesAndResults() => With(async place =>
    {
        var panel = place.Panel;
        Choose(panel, "qwen");
        await panel.CheckAsync();
        Preferences.Of(place.Services).SetLanguage("en-US");
        Assert.AreEqual(("Qwen (Alibaba)", "Not set up", "Please enter the API key first."),
            (panel.NameText.Text, StateOf(panel, "qwen"), panel.ResultText.Text));
        var texts = Ui.Find<TextBlock>(panel).Select(t => new TextRange(t.ContentStart, t.ContentEnd).Text);
        Assert.AreEqual("", string.Join(" / ", texts.Where(t => t.Any(c => c is >= '\u4e00' and <= '\u9fff'))));
    });

    [TestMethod]
    public Task KeyPage_OpensInTheBrowser() => With(place =>
    {
        Choose(place.Panel, "anthropic");
        place.Panel.KeyPageLink.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent, place.Panel.KeyPageLink));
        CollectionAssert.AreEqual(new[] { Provider("anthropic").KeyPage }, ((FakeSystem)place.Services.System).Opened);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task EveryProblem_HasASentence() => With(place =>
    {
        foreach (var problem in Enum.GetValues<AiProblem>())
            Assert.IsGreaterThan(5, AiAccess.Explain(new AiException(problem)).Length, problem.ToString());
        return Task.CompletedTask;
    });
}
