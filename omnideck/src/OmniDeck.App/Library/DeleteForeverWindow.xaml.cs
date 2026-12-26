using System.Windows;
using OmniDeck.App.Shell;
using OmniDeck.Core.Library;

namespace OmniDeck.App.Library;

/// <summary>Asks before something is deleted that the recycle bin cannot bring back.</summary>
public partial class DeleteForeverWindow : DialogWindow
{
    private const int LongestTitle = 80;

    private DeleteForeverWindow(string title, string body)
    {
        InitializeComponent();
        Title = title;
        BodyText.Text = body;
    }

    public static DeleteForeverWindow ForOne(Favorite favorite)
    {
        var title = favorite.Title.Length <= LongestTitle ? favorite.Title : favorite.Title[..LongestTitle] + "…";
        return new DeleteForeverWindow(Texts.Get("Library.DeleteTitle"), Texts.Format("Library.DeleteBody", title));
    }

    public static DeleteForeverWindow ForAll(int count) =>
        new(Texts.Get("Library.EmptyTitle"), Texts.Format("Library.EmptyBody", count));

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
