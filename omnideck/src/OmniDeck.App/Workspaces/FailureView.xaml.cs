using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace OmniDeck.App.Workspaces;

/// <summary>Shown in a column instead of its page: what happened, and a button to load the page again.</summary>
public partial class FailureView : UserControl
{
    private readonly Action _reload;
    private readonly Action? _openExternal;

    /// <param name="title">Text key.</param>
    /// <param name="hint">Text key.</param>
    /// <param name="openExternal">Left out when another browser would not help.</param>
    public FailureView(string title, string hint, Action reload, Action? openExternal = null)
    {
        InitializeComponent();
        _reload = reload;
        _openExternal = openExternal;
        TitleText.SetResourceReference(TextBlock.TextProperty, title);
        HintText.SetResourceReference(TextBlock.TextProperty, hint);
        ExternalButton.Visibility = openExternal is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnReload(object sender, RoutedEventArgs e) => _reload();
    private void OnExternal(object sender, RoutedEventArgs e) => _openExternal?.Invoke();
}

/// <summary>One plain sentence for each reason why a page did not open.</summary>
public static class FailureText
{
    /// <summary>
    /// The text key, or null to leave the browser's page alone: loading was only stopped, or the reason is
    /// unknown and the browser's own page, for example a security warning, says more than this app could.
    /// </summary>
    public static string? For(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.Unknown => null,
        CoreWebView2WebErrorStatus.Disconnected => "Failure.Offline",
        CoreWebView2WebErrorStatus.HostNameNotResolved => "Failure.NoServer",
        CoreWebView2WebErrorStatus.Timeout => "Failure.Timeout",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
            or CoreWebView2WebErrorStatus.CertificateExpired
            or CoreWebView2WebErrorStatus.CertificateIsInvalid
            or CoreWebView2WebErrorStatus.CertificateRevoked
            or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors => "Failure.Certificate",
        _ => "Failure.Other",
    };
}
