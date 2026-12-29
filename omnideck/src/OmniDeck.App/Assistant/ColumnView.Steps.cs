using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OmniDeck.App.Columns;

/// <summary>What the user has to do on this page before the assistant can go on. It stands above the page, because the page is where it is done.</summary>
public partial class ColumnView
{
    private Func<string>? _steps;
    private TextBlock? _stepsText;

    /// <summary>Null when there is no answer to go on with.</summary>
    internal Button? GoOnButton { get; private set; }

    /// <summary>Empty when there is nothing to do.</summary>
    internal string Steps => _steps?.Invoke() ?? "";

    /// <param name="steps">Null when it is done.</param>
    /// <param name="goOn">Null when there is no answer to go on with.</param>
    internal void ShowSteps(Func<string>? steps, Action? goOn = null)
    {
        if (steps is null && _steps is null) return; // the row may hold another note
        (_steps, _stepsText, GoOnButton) = (steps, null, null);
        NoteHost.Child = null;
        NoteHost.Visibility = steps is null ? Visibility.Collapsed : Visibility.Visible;
        if (steps is null) return;
        _stepsText = new TextBlock { Text = steps(), FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(_stepsText, AutomationLiveSetting.Polite);
        var content = new StackPanel { Children = { _stepsText } };
        if (goOn is not null)
        {
            GoOnButton = new Button { Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
            GoOnButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
            GoOnButton.SetResourceReference(ContentProperty, "Ask.GoOn");
            GoOnButton.Click += (_, _) => goOn();
            content.Children.Add(GoOnButton);
        }
        NoteHost.Child = content;
    }

    /// <summary>After the language was switched.</summary>
    private void WriteSteps()
    {
        if (_stepsText is not null) _stepsText.Text = Steps;
    }
}
