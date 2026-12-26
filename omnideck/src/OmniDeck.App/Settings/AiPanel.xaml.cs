using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Settings;

/// <summary>An entry of the list. The entries stay the same objects, so that the selection and the keyboard stay where they are.</summary>
public sealed class AiRow(AiProvider provider) : ObservableObject
{
    private string _name = "", _state = "";

    public AiProvider Provider { get; } = provider;
    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>What is still missing, or that the service can be used.</summary>
    public string State { get => _state; set => Set(ref _state, value); }

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => $"{Name}, {State}";
}

/// <summary>
/// Sets up the AI services. Like everything in the settings window, a change is saved as soon as the field is left.
/// A saved key is never shown again. A server is contacted only by the button "check".
/// </summary>
public partial class AiPanel : UserControl
{
    private readonly AppServices _services;
    private readonly AiAccess _ai;
    private readonly List<AiRow> _rows = [.. AiProviders.All.Select(p => new AiRow(p))];
    private AiProvider _shown;
    private Func<string>? _result; // made again when the language changes
    private CancellationTokenSource? _check;
    private bool _filling;

    public AiPanel(AppServices services)
    {
        InitializeComponent();
        _services = services;
        _ai = AiAccess.Of(services);
        _shown = _ai.Settings.Default ?? AiProviders.All[0];
        Loaded += (_, _) =>
        {
            Preferences.Of(services).LanguageChanged += Fill;
            _ai.Settings.Changed += ShowState;
        };
        Unloaded += (_, _) =>
        {
            Preferences.Of(services).LanguageChanged -= Fill;
            _ai.Settings.Changed -= ShowState;
        };
        Providers.ItemsSource = _rows;
        Providers.SelectedItem = _rows.Find(r => r.Provider == _shown);
        Fill();
    }

    /// <summary>Saves what is still in a field, and ends a check that is running. Called before the window closes.</summary>
    public void Finish()
    {
        _check?.Cancel();
        SaveKey();
        SaveAddress();
    }

    // ---- Showing ----

    private void Fill()
    {
        _filling = true;
        NameText.Text = AiAccess.NameOf(_shown);
        KeyPageText.Visibility = _shown.KeyPage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ModelBox.ItemsSource = _ai.Models.GetValueOrDefault(_shown.Id);
        ModelBox.Text = _ai.Settings.Model(_shown);
        AddressBox.Text = _ai.Settings.Address(_shown);
        ShowAddressNote(isBad: false);
        _filling = false;
        ShowState();
        ShowResult(_result);
    }

    /// <summary>Everything that follows from the saved values; the fields themselves are left alone.</summary>
    private void ShowState()
    {
        var state = _ai.Settings.KeyState(_shown);
        ShowKeyNote(state switch
        {
            AiKeyState.Saved => "Ai.KeySaved",
            AiKeyState.Unreadable => "Ai.KeyUnreadable",
            _ => _shown.IsCustom ? "Ai.KeyOptional" : "Ai.KeyNote",
        }, isBad: state == AiKeyState.Unreadable);
        RemoveKeyButton.Visibility = state == AiKeyState.None ? Visibility.Collapsed : Visibility.Visible;

        var first = _ai.Settings.Default;
        DefaultButton.Visibility = _ai.Settings.IsReady(_shown) && first != _shown ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in _rows) (row.Name, row.State) = (AiAccess.NameOf(row.Provider), Texts.Get(StateOf(row.Provider, first)));
    }

    private string StateOf(AiProvider provider, AiProvider? first)
    {
        if (provider == first) return "Ai.StateDefault";
        if (_ai.Settings.IsReady(provider)) return "Ai.StateReady";
        if (_ai.Settings.KeyState(provider) == AiKeyState.Unreadable) return "Ai.StateUnreadable";
        return _ai.Settings.Connect(provider) is null ? "Ai.StateNone" : "Ai.StateNoModel";
    }

    private void ShowKeyNote(string key, bool isBad) => ShowNote(KeyNote, key, isBad);

    private void ShowAddressNote(bool isBad) =>
        ShowNote(AddressNote, isBad ? "Ai.AddressBad" : _shown.IsCustom ? "Ai.AddressCustom" : "Ai.AddressNote", isBad);

    private static void ShowNote(TextBlock note, string key, bool isBad)
    {
        note.Text = Texts.Get(key);
        note.SetResourceReference(ForegroundProperty, isBad ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private void ShowResult(Func<string>? result)
    {
        _result = result;
        ResultText.Text = result?.Invoke() ?? "";
        ResultText.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- Changing ----

    private void OnProvider(object sender, SelectionChangedEventArgs e)
    {
        if (Providers.SelectedItem is not AiRow row || row.Provider == _shown) return;
        Finish(); // for the service shown until now
        _shown = row.Provider;
        _result = null;
        KeyBox.Clear(); // what is left there was no key
        Fill();
    }

    private void OnKeyLeft(object sender, KeyboardFocusChangedEventArgs e) => SaveKey();

    /// <returns>False when the text in the field cannot be a key.</returns>
    private bool SaveKey()
    {
        var text = KeyBox.Password;
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowState(); // a complaint about an earlier text is over
            return true;
        }
        if (!AiSettings.IsKey(text))
        {
            ShowKeyNote("Ai.KeyBad", isBad: true);
            return false;
        }
        KeyBox.Clear();
        _ai.Settings.SetKey(_shown, text);
        _ai.Models.Remove(_shown.Id); // another key may allow other models
        return true;
    }

    private void OnRemoveKey(object sender, RoutedEventArgs e)
    {
        _check?.Cancel();
        KeyBox.Clear();
        _ai.Settings.RemoveKey(_shown);
        ShowResult(null);
        KeyBox.Focus(); // the button is gone
    }

    private void OnModel(object sender, TextChangedEventArgs e)
    {
        if (_filling || ModelBox.Text.Trim() == _ai.Settings.Model(_shown)) return;
        _ai.Settings.SetModel(_shown, ModelBox.Text);
        ShowResult(null); // it was about the other model
    }

    private void OnAddressLeft(object sender, KeyboardFocusChangedEventArgs e) => SaveAddress();

    private bool SaveAddress()
    {
        var before = _ai.Settings.Address(_shown);
        var isGood = _ai.Settings.TrySetAddress(_shown, AddressBox.Text);
        ShowAddressNote(!isGood);
        if (!isGood) return false;
        AddressBox.Text = _ai.Settings.Address(_shown);
        if (AddressBox.Text != before) _ai.Models.Remove(_shown.Id);
        return true;
    }

    private void OnDefault(object sender, RoutedEventArgs e)
    {
        _ai.Settings.SetDefault(_shown);
        CheckButton.Focus(); // the button is gone
    }

    private void OnKeyPage(object sender, RoutedEventArgs e) => _services.System.OpenExternal(_shown.KeyPage);

    // ---- Checking ----

    private async void OnCheck(object sender, RoutedEventArgs e) => await CheckAsync();

    /// <summary>Asks for the list of models and, when a model is chosen, for one word. Only that shows that the model really answers.</summary>
    internal async Task CheckAsync()
    {
        if (!SaveKey() | !SaveAddress()) return;
        var provider = _shown;
        if (_ai.Settings.Connect(provider) is not { } connection)
        {
            ShowResult(() => Texts.Get(provider.IsCustom && _ai.Settings.Address(provider).Length == 0 ? "Ai.NeedsAddress" : "Ai.NeedsKey"));
            return;
        }

        using var check = _check = new CancellationTokenSource();
        CheckButton.IsEnabled = false;
        ShowResult(() => Texts.Get("Ai.Checking"));
        Func<string> result;
        try
        {
            result = await TryAsync(connection, check.Token);
        }
        catch (AiException problem)
        {
            _services.Log.Write("ai-check-failed", error: problem);
            result = () => AiAccess.Explain(problem);
        }
        catch (OperationCanceledException)
        {
            return; // another service is shown now, or the window is closed
        }
        finally
        {
            if (_check == check) _check = null;
            CheckButton.IsEnabled = true;
        }
        if (!check.IsCancellationRequested) ShowResult(result);
    }

    private async Task<Func<string>> TryAsync(AiConnection connection, CancellationToken cancel)
    {
        IReadOnlyList<string> models = [];
        try
        {
            models = await _ai.Client.ModelsAsync(connection, cancel);
            cancel.ThrowIfCancellationRequested();
            _ai.Models[connection.Provider.Id] = models;
            _filling = true; // the new list must not change what is entered
            var text = ModelBox.Text;
            ModelBox.ItemsSource = models;
            ModelBox.Text = text;
            _filling = false;
        }
        catch (AiException e) when (e.Problem is AiProblem.NotFound or AiProblem.NotUnderstood)
        {
            // Not every service has such a list. The model can still be typed, and then the question decides.
            if (connection.Model.Length == 0) return () => Texts.Get("Ai.NoList");
        }
        if (connection.Model.Length == 0)
            return () => models.Count == 0 ? Texts.Get("Ai.NoList") : Texts.Format("Ai.ChooseModel", models.Count);

        await _ai.Client.AskAsync(connection, "Reply with one word.", "Reply with the word OK.", cancel);
        return () => Texts.Format("Ai.Works", connection.Model);
    }
}
