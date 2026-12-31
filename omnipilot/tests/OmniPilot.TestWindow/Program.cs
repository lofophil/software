namespace OmniPilot.TestWindow;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => OmniPilot.App.Testing.TestWindow.Run(args);
}
