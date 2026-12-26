using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OmniDeck.Core.Data;

/// <summary>
/// Local log. Records time, event name, column id, exception type, HResult and call site only.
/// Exception messages are never written because they can contain web addresses.
/// </summary>
public sealed class AppLog(string folder, long maxBytes = 1024 * 1024)
{
    private const int KeepFiles = 3;
    private readonly Lock _gate = new();

    public string CurrentFile => Path.Combine(folder, "omnideck.log");

    /// <param name="eventName">A constant name from the source code, never page data.</param>
    public void Write(string eventName, long? columnId = null, Exception? error = null)
    {
        var line = new StringBuilder(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(eventName);
        if (columnId is { } id) line.Append(" column=").Append(id);
        for (var e = error; e is not null; e = e.InnerException)
            line.Append(" [").Append(e.GetType().FullName)
                .Append(" 0x").Append(e.HResult.ToString("X8", CultureInfo.InvariantCulture))
                .Append(" at ").Append(CallSite(e)).Append(']');
        line.Append(Environment.NewLine);

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                Rotate();
                File.AppendAllText(CurrentFile, line.ToString(), Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A log that cannot be written must not stop the app; keep a trace for a debugger.
                Trace.WriteLine($"log unavailable: {e.GetType().Name}");
            }
        }
    }

    private void Rotate()
    {
        var info = new FileInfo(CurrentFile);
        if (!info.Exists || info.Length < maxBytes) return;
        for (var i = KeepFiles - 1; i >= 1; i--)
        {
            var from = i == 1 ? CurrentFile : Numbered(i - 1);
            if (File.Exists(from)) File.Move(from, Numbered(i), overwrite: true);
        }
    }

    private string Numbered(int i) => Path.Combine(folder, $"omnideck.{i}.log");

    private static string CallSite(Exception e)
    {
        var frames = new StackTrace(e, fNeedFileInfo: true).GetFrames();
        var frame = frames.FirstOrDefault(f => f.GetMethod()?.DeclaringType?.FullName?.StartsWith("OmniDeck.", StringComparison.Ordinal) == true)
                    ?? frames.FirstOrDefault();
        var method = frame?.GetMethod();
        return method is null ? "?" : $"{method.DeclaringType?.FullName}.{method.Name}:{frame!.GetFileLineNumber()}";
    }
}
