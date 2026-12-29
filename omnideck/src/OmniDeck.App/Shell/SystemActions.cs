using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace OmniDeck.App.Shell;

/// <summary>Actions that reach outside the app. Tests replace them so nothing real is opened.</summary>
public class SystemActions
{
    /// <summary>Opens a web address in the default browser. Anything but http and https is refused.</summary>
    public virtual bool OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return false;
        using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return true;
    }

    /// <summary>
    /// The text on the clipboard now, or null when there is none. The program that has copied it may have to deliver it first, and one
    /// that does not respond must not hold up the windows. So this waits on a thread of its own, and not for long.
    /// </summary>
    public virtual async Task<string?> ReadTextAsync()
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => answer.TrySetResult(ReadText())) { IsBackground = true, Name = "clipboard" };
        thread.SetApartmentState(ApartmentState.STA); // Windows gives the clipboard only to such a thread
        thread.Start();
        return await Task.WhenAny(answer.Task, Task.Delay(ClipboardPatience)) == answer.Task ? await answer.Task : null;
    }

    private static readonly TimeSpan ClipboardPatience = TimeSpan.FromSeconds(2);

    private static string? ReadText()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (Exception e) when (e is ExternalException or OutOfMemoryException or IOException)
            {
                if (attempt == 5) return null; // the caller tells the user that nothing could be read
                Thread.Sleep(40);
            }
        }
    }

    public virtual void CopyText(string text)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return;
            }
            catch (COMException) when (attempt < 5)
            {
                Thread.Sleep(40); // another program, often remote desktop, holds the clipboard briefly
            }
        }
    }
}
