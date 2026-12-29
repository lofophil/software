using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using OmniDeck.App.Assistant;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.Core.Assistant;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Trends;

/// <summary>An event on the time line.</summary>
/// <param name="Sites">Of the platforms that tell it, for the coloured tiles.</param>
/// <param name="From">The names of these platforms.</param>
public sealed record EventRow(MapEvent Event, string Time, IReadOnlyList<string> Sites, string From)
{
    public string Title => Event.Title;
    public string Detail => Event.Detail;
    public bool HasDetail => Event.Detail.Length > 0;

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Texts.Format("Trends.InWorkspace", Title, Time);
}

/// <summary>
/// Shows the events of a finished question over time and as a network. It has a place of its own beside the assistant and is filled
/// by itself after each summary. What it knows comes from the same pages and goes only to the company that has written the summary.
/// Each diagram can also be taken out into a window of its own, both at the same time.
/// </summary>
public partial class TrendsPanel : UserControl
{
    private const string ShapeKey = "network_shape";

    private readonly MainWindow _window;
    private readonly AppServices _services;
    private readonly AssistantWork _work = new();
    private readonly Dictionary<Border, PanelWindow> _out = []; // by the place the diagram comes from
    private AiProvider? _provider;
    private Findings? _findings;
    private int _fromPlatforms; // so many of the sources, the first ones, came from the assistant
    private EventMap? _map;
    private Func<string>? _status;
    private bool _isProblem;

    public TrendsPanel(MainWindow window, AppServices services)
    {
        InitializeComponent();
        (_window, _services) = (window, services);
        _work.Changed += ShowButtons;
        Chart.Chosen += ShowEvent;
        TimePage.SizeChanged += (_, _) => Chart.Follow(TimePage.ActualHeight);
        if (Enum.TryParse<NetworkShape>(window.Db.GetSetting(ShapeKey), out var shape) && Enum.IsDefined(shape)) Network.Shape = shape;
        Network.ShapeChosen += chosen => window.Db.SetSetting(ShapeKey, chosen.ToString());
        ShowPlaces();

        var preferences = Preferences.Of(services);
        preferences.LanguageChanged += ShowAll;
        window.Closed += (_, _) =>
        {
            _work.Stop();
            preferences.LanguageChanged -= ShowAll;
        };
    }

    public event Action? CloseRequested;

    internal IReadOnlyList<EventRow> Rows => (IReadOnlyList<EventRow>?)Events.ItemsSource ?? [];
    internal bool IsWorking => _work.IsRunning;

    /// <summary>What the diagrams on screen are made from.</summary>
    internal IReadOnlyList<string> SourceNames => [.. (_findings?.Sources ?? []).Select(s => s.Title)];

    /// <summary>Makes the diagrams again with one more source, or the first ones.</summary>
    /// <param name="question">Only used when there is nothing to add to.</param>
    internal Task AddAsync(AiProvider provider, string question, Finding source) => MakeAsync(provider, _findings is { } known
        ? known with { Sources = [.. known.Sources, source] }
        : new Findings(question, DateTime.Now, [source], []));

    /// <summary>
    /// The assistant has finished a question, or has added one more platform to the same one. Texts the user has added meanwhile stay
    /// part of it, but they go only to the company to which the user has agreed to send them.
    /// </summary>
    internal Task ShowAsync(AiProvider provider, Findings findings)
    {
        var isSame = _findings is { } known && _provider == provider && known.Question == findings.Question && known.ReadAt == findings.ReadAt;
        IReadOnlyList<Finding> added = isSame ? [.. _findings!.Sources.Skip(_fromPlatforms)] : [];
        _fromPlatforms = findings.Sources.Count;
        return MakeAsync(provider, findings with { Sources = [.. findings.Sources, .. added] });
    }

    /// <summary>Makes the diagrams for a finished question. Those of the question before go away.</summary>
    internal async Task MakeAsync(AiProvider provider, Findings findings)
    {
        (_provider, _findings, _map) = (provider, findings, null);
        SetStatus(() => Texts.Get("Trends.Making"));
        ShowAll();
        await _work.RunAsync(async cancel =>
        {
            try
            {
                var ai = AiAccess.Of(_services);
                if (ai.Settings.Connect(provider) is not { } connection)
                {
                    SetStatus(() => Texts.Get("Assistant.NoService"), isProblem: true); // its key was removed meanwhile
                    return;
                }
                var map = await new AssistantRequests(ai.Client).MapAsync(connection, findings, Texts.Language, cancel);
                if (map is null)
                {
                    _services.Log.Write("trends-not-understood");
                    SetStatus(() => Texts.Get("Trends.NotUnderstood"), isProblem: true);
                }
                else if (map.Events.Count == 0) SetStatus(() => Texts.Get("Trends.Nothing"));
                else
                {
                    _map = map;
                    SetStatus(map.IsComplete ? null : () => Texts.Get("Trends.CutOff"));
                    ShowAll();
                }
            }
            catch (AiException problem)
            {
                _services.Log.Write("trends-failed", error: problem);
                SetStatus(() => AiAccess.Explain(problem), isProblem: true);
            }
            catch (OperationCanceledException)
            {
                if (_findings == findings) SetStatus(() => Texts.Get("Assistant.Stopped")); // not when a new question took its place
            }
        });
    }

    // ---- Showing ----

    private void ShowAll()
    {
        ShowStatus();
        ShowButtons();
        EmptyText.Visibility = _findings is null ? Visibility.Visible : Visibility.Collapsed;
        About.Visibility = _findings is null ? Visibility.Collapsed : Visibility.Visible;
        Diagrams.Visibility = _map is null ? Visibility.Collapsed : Visibility.Visible;
        if (_findings is not { } findings) return;

        QuestionText.Text = findings.Question;
        var basis = Texts.Format("Trends.Basis", findings.Sources.Count, Join(findings.Sources.Select(s => s.Title)), $"{findings.ReadAt:yyyy-MM-dd HH:mm}");
        BasisText.ToolTip = BasisText.Text = basis;
        MissingText.ToolTip = MissingText.Text = findings.Missing.Count == 0 ? "" : Texts.Format("Trends.Missing", findings.Missing.Count, Join(findings.Missing));
        MissingText.Visibility = findings.Missing.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_map is not { } map)
        {
            Events.ItemsSource = null;
            return;
        }

        string[] sites = [.. findings.Sources.Select(s => s.Site)];
        Chart.Show(map.Events, sites);
        Events.ItemsSource = EventTrend.InOrder(map.Events).Select(e =>
        {
            string[] from = [.. e.Sources.Select(s => sites[s]).Distinct()];
            return new EventRow(e, e.Time?.ToString() ?? Texts.Get("Trends.NoTime"), from, Join(from.Select(Texts.SiteName)));
        }).ToList();
        Network.Show(map, sites);
        TimePage.ScrollToTop();
    }

    internal static string Join(IEnumerable<string> names) => string.Join(Texts.Get("Ask.Separator"), names);

    private void ShowButtons()
    {
        StopButton.Visibility = _work.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = _findings is not null && !_work.IsRunning && (_map is null || !_map.IsComplete) ? Visibility.Visible : Visibility.Collapsed;
        AskButton.Visibility = _findings is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetStatus(Func<string>? status, bool isProblem = false)
    {
        (_status, _isProblem) = (status, isProblem);
        ShowStatus();
    }

    private void ShowStatus()
    {
        StatusText.Text = _status?.Invoke() ?? "";
        StatusText.Visibility = _status is null ? Visibility.Collapsed : Visibility.Visible;
        StatusText.SetResourceReference(ForegroundProperty, _isProblem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    /// <summary>Brings an event of the time line into sight.</summary>
    private void ShowEvent(MapEvent chosen)
    {
        var place = Rows.ToList().FindIndex(r => r.Event == chosen);
        if (Events.ItemContainerGenerator.ContainerFromIndex(place) is not FrameworkElement entry) return;
        TimePage.ScrollToVerticalOffset(TimePage.VerticalOffset + entry.TranslatePoint(new Point(), TimePage).Y - 8);
    }

    // ---- Diagrams in windows of their own ----

    private Border CurrentHost => NetworkTab.IsChecked == true ? NetworkHost : TimeHost;

    internal PanelWindow? OwnWindow(bool network) => _out.GetValueOrDefault(network ? NetworkHost : TimeHost);

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) ShowPlaces();
    }

    private void OnMoveDiagram(object sender, RoutedEventArgs e)
    {
        if (_out.TryGetValue(CurrentHost, out var own))
        {
            own.Close();
            Window.GetWindow(this)?.Activate();
        }
        else TakeOut(CurrentHost);
    }

    /// <summary>The same control moves, so what is chosen and enlarged in it stays.</summary>
    private void TakeOut(Border host)
    {
        var diagram = (FrameworkElement)host.Child;
        host.Child = null;

        // The question and what is happening have to be seen there too. A diagram of the question before must not stay on screen.
        var head = new StackPanel { Margin = new Thickness(20, 14, 20, 6) };
        var question = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        question.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = QuestionText });
        var status = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        status.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = StatusText });
        status.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { Source = StatusText });
        status.SetBinding(VisibilityProperty, new Binding("Visibility") { Source = StatusText });
        head.Children.Add(question);
        head.Children.Add(status);
        diagram.SetBinding(VisibilityProperty, new Binding("Visibility") { Source = Diagrams });
        DockPanel.SetDock(head, Dock.Top);
        var content = new DockPanel { Children = { head, diagram } };

        var own = _out[host] = new PanelWindow(_window, content, host == NetworkHost ? "Trends.Network" : "Trends.Time");
        own.Closed += (_, _) =>
        {
            _out.Remove(host);
            content.Children.Remove(diagram);
            BindingOperations.ClearBinding(diagram, VisibilityProperty);
            host.Child = diagram;
            ShowPlaces();
        };
        ShowPlaces();
        own.Present();
    }

    private void ShowPlaces()
    {
        var isOut = _out.ContainsKey(CurrentHost);
        IsOutNote.Visibility = isOut ? Visibility.Visible : Visibility.Collapsed;
        var key = isOut ? "Panel.PutBack" : "Trends.TakeOut";
        DiagramButton.SetResourceReference(ContentProperty, isOut ? "Icon.Collapse" : "Icon.External");
        DiagramButton.SetResourceReference(ToolTipProperty, key);
        DiagramButton.SetResourceReference(AutomationProperties.NameProperty, key);
    }

    private void OnAsk(object sender, RoutedEventArgs e) => _window.Assistant.Show();

    private async void OnRetry(object sender, RoutedEventArgs e) => await MakeAsync(_provider!, _findings!);

    private void OnStop(object sender, RoutedEventArgs e) => _work.Stop();

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
