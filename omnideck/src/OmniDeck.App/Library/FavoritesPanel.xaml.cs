using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using OmniDeck.App.Shell;
using OmniDeck.Core.Library;

namespace OmniDeck.App.Library;

/// <summary>One favourite as the list shows it.</summary>
public sealed class FavoriteItem(Favorite favorite)
{
    // In the recycle bin the list is in the order of deleting, so that is the time shown.
    private readonly DateTime _time = (favorite.DeletedAt ?? favorite.CreatedAt).LocalDateTime;

    public Favorite Favorite => favorite;
    public string Site => favorite.Site;
    public string SiteName => Texts.SiteName(favorite.Site);
    public string Title => favorite.Title;
    public string Url => favorite.Url;

    /// <summary>False for a text that comes from no web page.</summary>
    public bool HasUrl => Url.Length > 0;

    /// <summary>For the tooltip, which would be an empty box without an address.</summary>
    public string? Address => HasUrl ? Url : null;
    public string Note => favorite.Note;
    public string Text => favorite.Text;
    public IReadOnlyList<string> Tags { get; } = favorite.TagList;
    public string Time => _time.ToString(_time.Year == DateTime.Now.Year ? "MM-dd HH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string FullTime => _time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public bool HasNote => Note.Length > 0;
    public bool HasText => Text.Length > 0;
    public bool HasTags => Tags.Count > 0;
    public bool InTrash => favorite.DeletedAt is not null;
    public bool OpensInColumn => FavoriteService.OpensInColumn(favorite);

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Title;
}

/// <summary>
/// Search, list, recycle bin and export. It has a place of its own beside the columns and never covers a page.
/// The user can also take it out into a window of its own.
/// </summary>
public partial class FavoritesPanel : UserControl
{
    private readonly MainWindow _window;
    private readonly FavoriteService _favorites;
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public FavoritesPanel(MainWindow window, FavoriteService favorites)
    {
        _window = window;
        _favorites = favorites;
        InitializeComponent();
        _typing.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Refresh();
        };
        favorites.Changed += RefreshIfVisible;
        window.Closed += (_, _) =>
        {
            _typing.Stop();
            favorites.Changed -= RefreshIfVisible;
        };
    }

    public event Action? CloseRequested;

    /// <summary>Asks where to put the export. Gets the suggested name; null means cancelled. Tests replace it.</summary>
    internal Func<string, string?> AskFile { get; set; } = AskWithDialog;

    internal IReadOnlyList<FavoriteItem> Shown => (IReadOnlyList<FavoriteItem>?)List.ItemsSource ?? [];

    private bool ShowsTrash => TrashTab.IsChecked == true;

    private void RefreshIfVisible()
    {
        if (IsVisible) Refresh();
    }

    private void Refresh()
    {
        _typing.Stop();
        var selected = (List.SelectedItem as FavoriteItem)?.Favorite.Id;
        var (count, trashCount) = (_favorites.Store.Count(), _favorites.Store.TrashCount());
        AllCount.Text = count.ToString(CultureInfo.InvariantCulture);
        TrashCount.Text = trashCount.ToString(CultureInfo.InvariantCulture);
        ExportButton.IsEnabled = count > 0;
        EmptyButton.IsEnabled = trashCount > 0;

        var items = (ShowsTrash ? _favorites.Store.Trash() : _favorites.Search.Find(SearchBox.Text)).ConvertAll(f => new FavoriteItem(f));
        List.ItemsSource = items;
        List.SelectedItem = items.Find(i => i.Favorite.Id == selected);
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ShowsTrash) EmptyText.SetResourceReference(TextBlock.TextProperty, "Library.TrashIsEmpty");
        else if (count > 0) EmptyText.SetResourceReference(TextBlock.TextProperty, "Library.NoMatch");
        else EmptyText.SetResourceReference(TextBlock.TextProperty, "Library.NoFavorites");
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        AllTools.Visibility = ShowsTrash ? Visibility.Collapsed : Visibility.Visible;
        TrashTools.Visibility = ShowsTrash ? Visibility.Visible : Visibility.Collapsed;
        ShowStatus(null);
        Refresh();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _typing.Stop();
        _typing.Start();
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SearchBox.Text.Length == 0) return;
        e.Handled = true;
        SearchBox.Clear();
    }

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // ---- One favourite ----

    private static Favorite Of(object sender) => ((FavoriteItem)((FrameworkElement)sender).DataContext).Favorite;

    /// <summary>The window the panel is in now: the main window or its own. Its questions appear there.</summary>
    private Window Here => Window.GetWindow(this) ?? _window;

    private async void OnOpen(object sender, RoutedEventArgs e)
    {
        var favorite = Of(sender);
        // The new column can be behind the panel's own window, or the main window minimised.
        if (Here != _window && FavoriteService.OpensInColumn(favorite)) _window.BringForward();
        await _favorites.OpenAsync(favorite, _window.Deck);
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        var favorite = Of(sender);
        var dialog = new EditFavoriteWindow(favorite) { Owner = Here };
        if (dialog.ShowDialog() == true) _favorites.Edit(favorite, dialog.TitleBox.Text, dialog.TagsBox.Text, dialog.NoteBox.Text);
    }

    private void OnDelete(object sender, RoutedEventArgs e) => _favorites.MoveToTrash(Of(sender));

    private void OnRestore(object sender, RoutedEventArgs e) => _favorites.Restore(Of(sender));

    private void OnDeleteForever(object sender, RoutedEventArgs e)
    {
        var favorite = Of(sender);
        if (Confirm(DeleteForeverWindow.ForOne(favorite))) _favorites.DeleteForever(favorite);
    }

    private void OnEmptyTrash(object sender, RoutedEventArgs e)
    {
        if (Confirm(DeleteForeverWindow.ForAll(_favorites.Store.TrashCount()))) _favorites.EmptyTrash();
    }

    private bool Confirm(Window dialog)
    {
        dialog.Owner = Here;
        return dialog.ShowDialog() == true;
    }

    // ---- Export ----

    private void OnExport(object sender, RoutedEventArgs e)
    {
        ShowStatus(null);
        var name = $"{Texts.Get("Library.CsvName")} {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv";
        if (AskFile(name) is not { } file) return;
        if (_favorites.Export(file) is { } count) ShowStatus(Texts.Format("Library.Exported", count, Path.GetFileName(file)));
        else ShowStatus(Texts.Format("Library.ExportFailed", Path.GetFileName(file)), isError: true);
    }

    private static string? AskWithDialog(string name)
    {
        var dialog = new SaveFileDialog
        {
            FileName = name,
            DefaultExt = ".csv",
            Filter = Texts.Get("Library.CsvType") + "|*.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void ShowStatus(string? text, bool isError = false)
    {
        StatusText.Text = text ?? "";
        StatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (isError) StatusText.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
        else StatusText.SetResourceReference(ForegroundProperty, "TextFillColorSecondaryBrush");
    }
}
