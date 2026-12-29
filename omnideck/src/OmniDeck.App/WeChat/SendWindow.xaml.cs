using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Assistant;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.WeChat;

/// <summary>Shows a text from WeChat and the company it would go to. Nothing is sent unless the user presses "Send" here.</summary>
public partial class SendWindow : DialogWindow
{
    private readonly MainWindow _window;

    /// <param name="purpose">Key of the title.</param>
    /// <param name="longest">The end of a longer text is left out, and the user is told so.</param>
    /// <param name="others">Names of what is sent together with it.</param>
    internal SendWindow(MainWindow window, string purpose, string text, int longest, IReadOnlyList<string> others)
    {
        InitializeComponent();
        (_window, Owner) = (window, window);
        SetResourceReference(TitleProperty, purpose);
        var part = PageText.Shorten(text, longest);
        TextToSend.MaxLength = longest;
        TextToSend.Text = part.Text;
        if (!part.IsWhole) Show(LengthText, Texts.Format("WeChat.Send.TooLong", longest));
        if (others.Count > 0) Show(SourcesText, Texts.Format("WeChat.Send.WithSources", others.Count, string.Join(Texts.Get("Ask.Separator"), others)));
        ShowCompany();
    }

    /// <summary>The company the user has seen. Null as long as none is set up.</summary>
    internal AiConnection? Connection { get; private set; }

    /// <summary>With the changes the user has made.</summary>
    internal string FinalText => TextToSend.Text.Trim();

    private static void Show(TextBlock place, string text) => (place.Text, place.Visibility) = (text, Visibility.Visible);

    private void ShowCompany()
    {
        Connection = _window.Assistant.Panel.Connection;
        CompanyText.Text = Connection is { } connection
            ? Texts.Format("WeChat.Send.CompanyIs", AiAccess.NameOf(connection.Provider), connection.Model)
            : Texts.Get("Assistant.NoService");
        SetupButton.Visibility = Connection is null ? Visibility.Visible : Visibility.Collapsed;
        ShowButton();
    }

    private void ShowButton() => ConfirmButton.IsEnabled = Connection is not null && FinalText.Length > 0;

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) ShowButton();
    }

    private void OnSetup(object sender, RoutedEventArgs e)
    {
        _window.OpenSettings(showAi: true);
        ShowCompany();
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
