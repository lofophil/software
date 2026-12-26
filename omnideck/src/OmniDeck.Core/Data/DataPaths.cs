namespace OmniDeck.Core.Data;

/// <summary>Where this installation keeps its data. Portable copies keep it next to the exe.</summary>
public sealed class DataPaths
{
    public const string PortableMarker = "portable.txt";

    /// <summary>Environment variable that names another data folder. It wins over everything else.</summary>
    public const string FolderVariable = "OMNIDECK_DATA_DIR";

    public DataPaths(string root, bool isPortable = false, bool isChosen = false)
    {
        Root = Path.GetFullPath(root);
        IsPortable = isPortable;
        IsChosen = isChosen;
    }

    public string Root { get; }
    public bool IsPortable { get; }

    /// <summary>The folder comes from <see cref="FolderVariable"/>.</summary>
    public bool IsChosen { get; }
    public string Database => Path.Combine(Root, "omnideck.db");
    public string WebView2 => Path.Combine(Root, "WebView2");
    public string Logs => Path.Combine(Root, "logs");

    /// <param name="chosen">Value of <see cref="FolderVariable"/>.</param>
    public static DataPaths Resolve(string exeFolder, string? localAppData = null, string? chosen = null)
    {
        if (!string.IsNullOrWhiteSpace(chosen)) return new DataPaths(chosen, isChosen: true);
        if (File.Exists(Path.Combine(exeFolder, PortableMarker)))
            return new DataPaths(Path.Combine(exeFolder, "Data"), isPortable: true);

        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new DataPaths(Path.Combine(localAppData, "OmniDeck"));
    }

    /// <summary>Creates the folder and proves it is writable. Throws IOException or UnauthorizedAccessException.</summary>
    public void EnsureWritable()
    {
        Directory.CreateDirectory(Root);
        var probe = Path.Combine(Root, $".write-{Guid.NewGuid():N}");
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
    }
}
