using System.Runtime.CompilerServices;
using System.Windows;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Settings;

/// <summary>
/// The AI services as the user has set them up. There is one per <see cref="AppServices"/>. Everything that needs AI starts here:
/// <code>
/// var ai = AiAccess.Of(services);
/// if (ai.Settings.Default is not { } provider) ... // nothing is set up yet: open the settings window with ShowAi()
/// var answer = await ai.Client.AskAsync(ai.Settings.Connect(provider)!, instructions, text, cancel);
/// </code>
/// </summary>
public sealed class AiAccess
{
    private static readonly ConditionalWeakTable<AppServices, AiAccess> All = [];

    private AiAccess(AppServices services) => Settings = new AiSettings(services.Db, new WindowsSecretBox());

    public static AiAccess Of(AppServices services) => All.GetValue(services, s => new AiAccess(s));

    public AiSettings Settings { get; }

    /// <summary>Opens no connection before its first request.</summary>
    public AiClient Client { get; internal set; } = new();

    /// <summary>Models a service has listed since the program was started.</summary>
    internal Dictionary<string, IReadOnlyList<string>> Models { get; } = [];

    /// <summary>Name in the current language.</summary>
    public static string NameOf(AiProvider provider) =>
        Application.Current.TryFindResource("Ai.Name." + provider.Id) as string ?? provider.Name;

    /// <summary>A sentence for the user, followed by what the service itself says.</summary>
    public static string Explain(AiException problem)
    {
        var text = Texts.Get($"Ai.Problem.{problem.Problem}");
        if (problem.Status != 0) text = Texts.Format("Ai.WithStatus", text, problem.Status);
        return problem.Detail.Length == 0 ? text : text + Environment.NewLine + Texts.Format("Ai.ServiceSays", problem.Detail);
    }
}
