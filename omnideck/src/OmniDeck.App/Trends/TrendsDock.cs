using OmniDeck.App.Shell;
using OmniDeck.App.Trends;

namespace OmniDeck.App.Trends
{
    /// <summary>Puts the diagrams into a main window. They are made after each finished summary of the assistant in the same window.</summary>
    public sealed class TrendsDock : SideDock<TrendsPanel>
    {
        public TrendsDock(MainWindow window, AppServices services)
            : base(window, new TrendsPanel(window, services), width: 760, "Icon.Trends", "Trends.Short")
        {
            Panel.CloseRequested += Toggle;
            window.Assistant.Panel.Ask.Summarized += async (provider, findings) => await Panel.MakeAsync(provider, findings);
        }
    }
}

namespace OmniDeck.App.Shell
{
    public partial class MainWindow
    {
        internal TrendsDock Trends { get; private set; } = null!;
    }
}
