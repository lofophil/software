using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OmniDeck.App.Shell;

namespace OmniDeck.App.WeChat;

/// <summary>One of several WeChat windows, described without reading anything in it.</summary>
internal sealed record WeChatChoice(WeChatWindow Window, string Name)
{
    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Name;
}

/// <summary>What there is to see of the place for WeChat: the buttons above it, a line for messages, and the explanation while WeChat is not there.</summary>
public partial class WeChatPanel : UserControl
{
    private static readonly TimeSpan HintTime = TimeSpan.FromSeconds(6);

    /// <summary>How long the words to search for are of use. After the button was pressed, only until they are pasted.</summary>
    private static readonly TimeSpan SearchTime = TimeSpan.FromMinutes(10), PasteTime = TimeSpan.FromSeconds(30);

    private readonly DispatcherTimer _hintEnds = new() { Interval = HintTime };
    private readonly DispatcherTimer _searchEnds = new();
    private Func<string>? _title;
    private Func<string>? _text;
    private Func<string>? _hint;

    public WeChatPanel()
    {
        InitializeComponent();
        _hintEnds.Tick += (_, _) => ShowHint(null);
        _searchEnds.Tick += (_, _) => EndSearch();
        ToFrontButton.Click += (_, _) => LetSearch(PasteTime);
        ShowHint(null);
    }

    internal event Action<WeChatWindow>? Chosen;
    internal event Action<WeChatWindow>? ShowRequested;

    internal string Hint => HintText.Text;
    internal string Message => MessageTitle.Text;

    internal void ShowMessage(Func<string> title, Func<string> text, bool canDock)
    {
        (_title, _text) = (title, text);
        DockButton.Visibility = canDock ? Visibility.Visible : Visibility.Collapsed;
        Choices.ItemsSource = null;
        Refresh();
    }

    internal void ShowChoices(IReadOnlyList<WeChatChoice> choices) => Choices.ItemsSource = choices;

    /// <summary>Shown for a few seconds. Then the line says again how the buttons are used.</summary>
    internal void ShowHint(Func<string>? hint, bool isProblem = false)
    {
        _hintEnds.Stop();
        _hint = hint;
        if (hint is not null) _hintEnds.Start();
        HintText.SetResourceReference(ForegroundProperty, isProblem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        Refresh();
    }

    /// <summary>The keywords of a search are on the clipboard. Stays on screen; other messages take its place only for their time.</summary>
    internal void OfferSearch()
    {
        LetSearch(SearchTime);
        ShowHint(null);
    }

    private void LetSearch(TimeSpan time)
    {
        _searchEnds.Stop();
        _searchEnds.Interval = time;
        _searchEnds.Start();
    }

    internal void EndSearch()
    {
        _searchEnds.Stop();
        Refresh();
    }

    /// <summary>Also after the language was switched.</summary>
    internal void Refresh()
    {
        MessageTitle.Text = _title?.Invoke() ?? "";
        MessageText.Text = _text?.Invoke() ?? "";
        var isSearch = _hint is null && _searchEnds.IsEnabled;
        HintText.Text = _hint?.Invoke() ?? Texts.Get(isSearch ? "WeChat.SearchHere" : "WeChat.CopyFirst");
        HintText.ToolTip = HintText.Text;
        ToFrontButton.Visibility = isSearch ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Stop()
    {
        _hintEnds.Stop();
        _searchEnds.Stop();
    }

    private void OnChoose(object sender, RoutedEventArgs e) => Chosen?.Invoke(Of(sender));
    private void OnShow(object sender, RoutedEventArgs e) => ShowRequested?.Invoke(Of(sender));
    private static WeChatWindow Of(object sender) => ((WeChatChoice)((FrameworkElement)sender).DataContext).Window;
}
