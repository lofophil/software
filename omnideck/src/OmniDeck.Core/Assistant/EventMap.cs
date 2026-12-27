using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OmniDeck.Core.Assistant;

public enum TimePrecision { Year, Month, Day, Minute }

/// <summary>When something happened, only as exact as the material says it.</summary>
/// <param name="Start">The first moment of the year, month or day.</param>
public sealed partial record EventTime(DateTime Start, TimePrecision Precision)
{
    /// <returns>Null when the text is not a time in the agreed form. A time is never completed by a guess.</returns>
    public static EventTime? TryParse(string? text)
    {
        var parts = Form().Match(text?.Trim() ?? "");
        if (!parts.Success) return null;
        int Part(int group, int missing) => parts.Groups[group].Success ? int.Parse(parts.Groups[group].Value, CultureInfo.InvariantCulture) : missing;
        try
        {
            var start = new DateTime(Part(1, 0), Part(2, 1), Part(3, 1), Part(4, 0), Part(5, 0), 0);
            var precision = parts.Groups[4].Success ? TimePrecision.Minute : parts.Groups[3].Success ? TimePrecision.Day
                : parts.Groups[2].Success ? TimePrecision.Month : TimePrecision.Year;
            if (parts.Groups[6].Success) start = DateTimeOffset.Parse(parts.Value, CultureInfo.InvariantCulture).LocalDateTime;
            return new EventTime(start, precision);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or FormatException)
        {
            return null; // for example 30 February
        }
    }

    /// <summary>For example 2026-12-25 14:30, or only 2026-12.</summary>
    public override string ToString() => Start.ToString(
        Precision switch { TimePrecision.Year => "yyyy", TimePrecision.Month => "yyyy-MM", TimePrecision.Day => "yyyy-MM-dd", _ => "yyyy-MM-dd HH:mm" },
        CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(\d{4})(?:-(\d{2})(?:-(\d{2})(?:[T ](\d{2}):(\d{2})(?::\d{2}(?:\.\d+)?)?(Z|[+-]\d{2}:\d{2})?)?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Form();
}

public enum ThingKind { Person, Organization, Place, Topic }

/// <param name="Sources">The platforms that tell it, as places in <see cref="Findings.Sources"/>. Never empty.</param>
public sealed record MapEvent(string Id, string Title, EventTime? Time, string Detail, IReadOnlyList<int> Sources);

/// <summary>Somebody or something that events have to do with.</summary>
public sealed record MapThing(string Id, string Name, ThingKind Kind, string Detail, IReadOnlyList<int> Sources);

/// <param name="From">Id of an event or a thing. The label reads from here to <paramref name="To"/>.</param>
public sealed record MapLink(string From, string To, string Label, IReadOnlyList<int> Sources);

/// <summary>What the platforms tell, as events over time and as a network.</summary>
/// <param name="IsComplete">False when the answer of the service was cut off and its end is missing.</param>
public sealed partial record EventMap(IReadOnlyList<MapEvent> Events, IReadOnlyList<MapThing> Things, IReadOnlyList<MapLink> Links, bool IsComplete)
{
    /// <summary>More than the service is asked for. A diagram with more could not be read.</summary>
    internal const int MostEvents = 30, MostThings = 30, MostLinks = 60;

    private const int LongestName = 80, LongestLabel = 30, LongestDetail = 400;

    /// <summary>
    /// Reads the answer of a service. Services do not always keep to the agreed form, so every entry is checked by itself: one that
    /// names no platform could not be verified by the user and is left out, and so is a link whose ends are missing.
    /// </summary>
    /// <param name="sources">Number of platforms in the request.</param>
    /// <returns>Null when the answer is not in the agreed form at all.</returns>
    public static EventMap? Parse(string answer, bool isComplete, int sources)
    {
        var start = answer.IndexOf('{');
        if (start < 0) return null;
        var text = WithoutHalfCharacters(answer[start..]);
        using var whole = TryRead(text[..(text.LastIndexOf('}') + 1)]);
        using var part = whole is null && Shortened(text) is { } shortened ? TryRead(shortened) : null;
        if ((whole ?? part)?.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
        if (!new[] { "events", "things", "links" }.Any(name => root.TryGetProperty(name, out _))) return null;

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var events = new List<MapEvent>();
        foreach (var e in Entries(root, "events"))
        {
            var (id, title, from) = (Text(e, "id", LongestName), Text(e, "title", LongestName), SourcesOf(e));
            if (events.Count == MostEvents || title.Length == 0 || from.Count == 0) continue;
            if (id.Length == 0) id = $"event {events.Count}"; // it can still stand on the time line
            if (ids.Add(id)) events.Add(new MapEvent(id, title, EventTime.TryParse(Text(e, "time", LongestName)), Text(e, "detail", LongestDetail), from));
        }

        var links = new List<MapLink>();
        foreach (var e in Entries(root, "links"))
        {
            var link = new MapLink(Text(e, "from", LongestName), Text(e, "to", LongestName), Text(e, "label", LongestLabel), SourcesOf(e));
            if (link.Sources.Count > 0 && !Same(link.From, link.To) && !links.Any(l => Same(l.From, link.From) && Same(l.To, link.To) && l.Label == link.Label)) links.Add(link);
        }

        var things = new List<MapThing>();
        foreach (var e in Entries(root, "things"))
        {
            var (id, name, from) = (Text(e, "id", LongestName), Text(e, "name", LongestName), SourcesOf(e));
            if (from.Count == 0) from = [.. links.Where(l => Same(l.From, id) || Same(l.To, id)).SelectMany(l => l.Sources).Distinct().Order()];
            if (things.Count == MostThings || id.Length == 0 || name.Length == 0 || from.Count == 0 || !ids.Add(id)) continue;
            things.Add(new MapThing(id, name, KindOf(Text(e, "kind", LongestName)), Text(e, "detail", LongestDetail), from));
        }

        links = [.. links.Where(l => ids.Contains(l.From) && ids.Contains(l.To)).Take(MostLinks)];
        things.RemoveAll(t => !links.Any(l => Same(l.From, t.Id) || Same(l.To, t.Id))); // alone it says nothing
        return new EventMap(events, things, links, isComplete && whole is not null);

        IReadOnlyList<int> SourcesOf(JsonElement entry)
        {
            JsonElement[] values = !entry.TryGetProperty("sources", out var list) ? [] : list.ValueKind switch
            {
                JsonValueKind.Array => [.. list.EnumerateArray()],
                JsonValueKind.Number or JsonValueKind.String => [list],
                _ => [],
            };
            if (values.Length == 0 && sources == 1) return [0]; // there is only one it can be from
            return [.. values.Select(v => int.TryParse(v.ToString(), CultureInfo.InvariantCulture, out var number) ? number - 1 : -1)
                .Where(i => i >= 0 && i < sources).Distinct().Order()];
        }
    }

    /// <summary>
    /// Leaves out every escape such as \ud83d that is only half of a character. JSON allows it, but reading such a text fails,
    /// and one cut emoji must not cost the whole diagram. What is left over can form another half, so it is done until nothing is found.
    /// </summary>
    internal static string WithoutHalfCharacters(string json)
    {
        while (true)
        {
            var shorter = Escape().Replace(json, m => m.Groups[1].Success ? "" : m.Value);
            if (shorter.Length == json.Length) return json;
            json = shorter;
        }
    }

    [GeneratedRegex(@"\\(?:u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|(u[dD][89a-fA-F][0-9a-fA-F]{2})|.)", RegexOptions.CultureInvariant)]
    private static partial Regex Escape();

    /// <summary>Services write the same id in different ways, for example E1 and e1.</summary>
    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static JsonDocument? TryRead(string json)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return null; // the caller goes on with a part, or says that the answer cannot be used
        }
    }

    /// <summary>An answer that breaks off in the middle, up to its last whole entry. Null when there is none.</summary>
    private static string? Shortened(string json)
    {
        var (open, inText, end) = (new Stack<char>(), false, 0);
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inText)
            {
                if (c == '\\') i++;
                else if (c == '"') inText = false;
            }
            else if (c == '"') inText = true;
            else if (c is '{' or '[') open.Push(c);
            else if (c is '}' or ']')
            {
                if (!open.TryPop(out _) || open.Count == 0) break;
                if (c == '}' && open.Count == 2) end = i + 1; // an entry of a list in the outer object
            }
        }
        return end == 0 ? null : json[..end] + "]}";
    }

    private static IEnumerable<JsonElement> Entries(JsonElement root, string name) =>
        root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object) : [];

    /// <summary>On one line. Empty when it is missing or something else than a text.</summary>
    private static string Text(JsonElement entry, string name, int longest)
    {
        if (!entry.TryGetProperty(name, out var value) || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return "";
        var text = string.Join(' ', value.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("**", "");
        return text.Length <= longest ? text : AssistantRequests.Beginning(text, longest - 1) + "…";
    }

    private static ThingKind KindOf(string kind) => kind.ToLowerInvariant() switch
    {
        "person" or "people" => ThingKind.Person,
        "organization" or "organisation" or "company" => ThingKind.Organization,
        "place" or "location" => ThingKind.Place,
        _ => ThingKind.Topic,
    };
}
