using System.Diagnostics;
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
