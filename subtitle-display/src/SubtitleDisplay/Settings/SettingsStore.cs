using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
namespace SubtitleDisplay;
[JsonConverter(typeof(JsonStringEnumConverter<RoomSource>))]
public enum RoomSource { Auto, Manual }
[JsonConverter(typeof(JsonStringEnumConverter<ObsMode>))]
public enum ObsMode { Local, Lan }
public sealed record ObsLayoutSettings
{
    public double FontPct { get; init; } = 4;
    public double WidthPct { get; init; } = 80;
    public double CenterXPct { get; init; } = 50;
    public double BottomPct { get; init; } = 6;
    public ObsLayoutSettings Validated() => this with { FontPct = Math.Clamp(FontPct, 1.5, 12), WidthPct = Math.Clamp(WidthPct, 30, 100), CenterXPct = Math.Clamp(CenterXPct, 0, 100), BottomPct = Math.Clamp(BottomPct, 0, 95) };
}
public sealed record ObsSettings
{
    public int SchemaVersion => 1;
    public bool ObsEnabled { get; init; }
    public ObsMode Mode { get; init; }
    public int? Port { get; init; }
    public string? AdapterId { get; init; }
    public string? LastIPv4 { get; init; }
    public ObsLayoutSettings Layout { get; init; } = new();
    public int AccessGeneration { get; init; }
    public string? ProtectedAccessCode { get; init; }
    public int? RulePort { get; init; }
}
internal static class SettingsStore
{
    static readonly object Gate = new();
    static Task _tail = Task.CompletedTask;
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    static readonly System.Collections.Generic.HashSet<string> Bad = new();
    public static bool Damaged => Bad.Count != 0;
    public static bool SaveFailed;
    public static string AppFile => Path.Combine(AppSettings.DataDirectory, "settings.json");
    public static string ObsFile => Path.Combine(AppSettings.LocalDataDirectory, "obs.json");
    static T Fields<T>(JsonElement root) where T : new()
    {
        T value = new();
        foreach (var prop in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.SetMethod == null || !root.TryGetProperty(prop.Name, out var field) || field.ValueKind == JsonValueKind.Null) continue;
            try
            {
                object? v = prop.Name == "Layout" ? Fields<ObsLayoutSettings>(field).Validated() : field.Deserialize(prop.PropertyType);
                if (v == null || v is double d && !double.IsFinite(d) || v is Enum e && !Enum.IsDefined(e.GetType(), e)) continue;
                if (prop.Name.EndsWith("Port") && v is int port && port is < 1024 or > 49151) continue;
                if (prop.Name.EndsWith("Color") && !System.Text.RegularExpressions.Regex.IsMatch((string)v, @"^#[a-fA-F0-9]{6}$")) continue;
                prop.SetValue(value, v);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException) { }
        }
        return value;
    }
    static T Load<T>(string file) where T : new()
    {
        try
        {
            Bad.Remove(file); if (!File.Exists(file)) return new();
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file).AsSpan().TrimStartBom());
            var root = doc.RootElement;
            if (root.TryGetProperty("SchemaVersion", out var ver) && ver.GetInt32() > 1) throw new JsonException();
            return Fields<T>(root);
        }
        catch { Bad.Add(file); Log.Event(LogCode.Load); return new(); }
    }
    static ReadOnlyMemory<byte> TrimStartBom(this Span<byte> b) => (b.StartsWith(new byte[] { 239, 187, 191 }) ? b[3..] : b).ToArray();
    public static AppSettings LoadApp() { try { return Load<AppSettings>(AppFile); } catch { SaveFailed = true; return new(); } }
    public static ObsSettings LoadObs()
    {
        ObsSettings v; try { v = Load<ObsSettings>(ObsFile); } catch { SaveFailed = true; return new(); }
        return Damaged || (v.Mode == ObsMode.Lan && (v.Port == null || v.ProtectedAccessCode == null)) ? v with { ObsEnabled = false } : v;
    }
    public static Task<bool> Save<T>(T value)
    {
        string file;
        try { file = value is AppSettings ? AppFile : ObsFile; } catch { SaveFailed = true; return Task.FromResult(false); }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        lock (Gate)
        {
            var task = _tail.ContinueWith(_ =>
            {
                string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    if (Bad.Contains(file)) return false;
                    File.WriteAllBytes(temp, data);
                    File.Move(temp, file, true);
                    return true;
                }
                catch { SaveFailed = true; Log.Event(LogCode.Save); return false; }
                finally { try { File.Delete(temp); } catch { } }
            }, TaskScheduler.Default);
            _tail = task; return task;
        }
    }
}
internal static class SecretBox
{
    const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    public static string Generate() => string.Create(12, 0, (chars, _) => { for (int i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]; });
    public static string Protect(string code) => Convert.ToBase64String(ProtectedData.Protect(System.Text.Encoding.ASCII.GetBytes(code), null, DataProtectionScope.CurrentUser));
    public static string? Open(string? encoded)
    {
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(encoded!), null, DataProtectionScope.CurrentUser);
            return bytes.Length == 12 ? System.Text.Encoding.ASCII.GetString(bytes) : null;
        }
        catch { return null; }
    }
}
