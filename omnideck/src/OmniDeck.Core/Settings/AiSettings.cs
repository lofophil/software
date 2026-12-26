using OmniDeck.Core.Data;

namespace OmniDeck.Core.Settings;

/// <summary>Encrypts keys so that only the same Windows user on the same computer can read them.</summary>
public interface ISecretBox
{
    string Protect(string secret);

    /// <summary>Null when it was protected by another user or on another computer, or is damaged.</summary>
    string? Unprotect(string stored);
}

public enum AiKeyState { None, Saved, Unreadable }

/// <summary>Everything one request needs. A class instead of a record, so that no text of it ever contains the key.</summary>
public sealed class AiConnection(AiProvider provider, string address, string key, string model)
{
    public AiProvider Provider { get; } = provider;
    public string Address { get; } = address;
    public string Key { get; } = key;

    /// <summary>Empty as long as the user has not chosen one.</summary>
    public string Model { get; } = model;

    public override string ToString() => Provider.Id;
}

/// <summary>Key, model and address of each AI service, and which one is used first. Any number of them can be set up.</summary>
public sealed class AiSettings(Database db, ISecretBox secrets)
{
    /// <summary>Raised after anything was saved.</summary>
    public event Action? Changed;

    private string? Get(AiProvider provider, string part) => db.GetSetting($"ai.{provider.Id}.{part}") is { Length: > 0 } saved ? saved : null;

    private void Set(string key, string value)
    {
        if ((db.GetSetting(key) ?? "") == value) return;
        db.SetSetting(key, value);
        Changed?.Invoke();
    }

    private void Set(AiProvider provider, string part, string value) => Set($"ai.{provider.Id}.{part}", value);

    // ---- Key ----

    /// <summary>Keys are sent in a header, which takes only visible ASCII characters.</summary>
    public static bool IsKey(string text) => text.Trim() is { Length: > 0 } key && key.All(c => c is > ' ' and <= '~');

    public AiKeyState KeyState(AiProvider provider) => Get(provider, "key") is not { } stored ? AiKeyState.None
        : secrets.Unprotect(stored) is null ? AiKeyState.Unreadable : AiKeyState.Saved;

    public void SetKey(AiProvider provider, string key)
    {
        if (!IsKey(key)) throw new ArgumentException("Not a key", nameof(key));
        Set(provider, "key", secrets.Protect(key.Trim()));
    }

    public void RemoveKey(AiProvider provider) => Set(provider, "key", "");

    // ---- Model and address ----

    public string Model(AiProvider provider) => Get(provider, "model") ?? "";

    public void SetModel(AiProvider provider, string model) => Set(provider, "model", model.Trim());

    public string Address(AiProvider provider) => Get(provider, "address") ?? provider.Address;

    /// <summary>An empty text brings back the address of the company.</summary>
    /// <returns>False when the address cannot be used; the saved one stays.</returns>
    public bool TrySetAddress(AiProvider provider, string text)
    {
        var address = "";
        if (!string.IsNullOrWhiteSpace(text) && !AiAddress.TryParse(text, out address)) return false;
        Set(provider, "address", address == provider.Address ? "" : address);
        return true;
    }

    // ---- Use ----

    /// <summary>Null as long as the key or the address is missing. The model may still be empty.</summary>
    public AiConnection? Connect(AiProvider provider)
    {
        var (address, stored) = (Address(provider), Get(provider, "key"));
        var key = stored is null ? "" : secrets.Unprotect(stored);
        if (address.Length == 0 || key is null || key.Length == 0 && !provider.IsCustom) return null;
        return new AiConnection(provider, address, key, Model(provider));
    }

    public bool IsReady(AiProvider provider) => Connect(provider) is { Model.Length: > 0 };

    /// <summary>All services that can answer, in the order of the settings window.</summary>
    public IReadOnlyList<AiProvider> Ready => [.. AiProviders.All.Where(IsReady)];

    /// <summary>The service to use unless the user picks another one: the chosen one, otherwise the first that is ready.</summary>
    public AiProvider? Default => AiProviders.Find(db.GetSetting("ai.default")) is { } chosen && IsReady(chosen) ? chosen : Ready.FirstOrDefault();

    public void SetDefault(AiProvider provider) => Set("ai.default", provider.Id);
}
