using OmniDeck.Core.Data;

namespace OmniDeck.App.Settings;

/// <summary>
/// Tells the installer that the installed program is running, so that it asks to close it before replacing or
/// removing files. A portable copy does not count: the installer never touches it.
/// </summary>
public static class InstalledCopy
{
    /// <summary>Also written in installer/OmniDeck.iss (AppMutex). A test compares the two.</summary>
    public const string MutexName = "OmniDeck-installed-running";

    /// <returns>To be kept until the program ends.</returns>
    public static IDisposable? MarkRunning(DataPaths paths) => paths.IsPortable ? null : new Mutex(false, MutexName);
}
