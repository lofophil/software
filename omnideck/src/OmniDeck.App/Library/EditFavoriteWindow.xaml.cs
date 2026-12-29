using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Shell;
using OmniDeck.Core.Library;

namespace OmniDeck.App.Library;

public partial class EditFavoriteWindow : DialogWindow
{
    public EditFavoriteWindow(Favorite favorite)
    {
        InitializeComponent();
        TitleBox.Text = favorite.Title;
        UrlText.Text = favorite.Url.Length > 0 ? favorite.Url : Texts.SiteName(favorite.Site);
        TagsBox.Text = favorite.Tags;
        NoteBox.Text = favorite.Note;
    }

    private void OnTitleChanged(object sender, TextChangedEventArgs e) => ConfirmButton.IsEnabled = !string.IsNullOrWhiteSpace(TitleBox.Text);

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
