using System.Security.Cryptography;
using System.Text;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Settings;

/// <summary>
/// The data protection of Windows (DPAPI). It is bound to the Windows user, so a copied database or a portable copy on
/// another computer does not give the keys away; they have to be entered again there, like the sign-ins of the sites.
/// </summary>
public sealed class WindowsSecretBox : ISecretBox
{
    private static readonly byte[] Purpose = "OmniDeck.ai-key"u8.ToArray();

    public string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Purpose, DataProtectionScope.CurrentUser));

    public string? Unprotect(string stored)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null; // the settings window says that the key has to be entered again
        }
    }
}
