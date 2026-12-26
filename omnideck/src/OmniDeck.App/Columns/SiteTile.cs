using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OmniDeck.Core.Accounts;

namespace OmniDeck.App.Columns;

/// <summary>Coloured letter that marks a site. Custom sites use the first letter of their domain.</summary>
public sealed class SiteTile : Border
{
    public static readonly DependencyProperty SiteProperty = DependencyProperty.Register(
        nameof(Site), typeof(string), typeof(SiteTile), new PropertyMetadata("", (d, _) => ((SiteTile)d).Update()));

    private readonly TextBlock _letter = new()
    {
        FontWeight = FontWeights.Bold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public SiteTile()
    {
        Width = Height = 20;
        CornerRadius = new CornerRadius(5);
        BorderThickness = new Thickness(1);
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)); // keeps the black tile visible on dark
        VerticalAlignment = VerticalAlignment.Center;
        Child = _letter;
        Update();
    }

    /// <summary>A platform name or a domain. Empty stands for "custom address".</summary>
    public string Site
    {
        get => (string)GetValue(SiteProperty);
        set => SetValue(SiteProperty, value);
    }

    private void Update()
    {
        var platform = Platform.BySite(Site);
        _letter.Text = platform?.Letter ?? (Site.Length > 0 ? Site[..1].ToUpperInvariant() : "W");
        _letter.FontSize = _letter.Text.Length > 1 ? 9.5 : 11; // two wide letters have to fit
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(platform?.Color ?? Platform.CustomColor));
    }
}
