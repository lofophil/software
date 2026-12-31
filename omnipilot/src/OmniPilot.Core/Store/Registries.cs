using System.Text.RegularExpressions;
using System.Windows;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Core.Store;

public sealed class ToolRegistry : IToolRegistry
{
    public const string BuiltIn = "core";
    private readonly object _lock = new();
    private readonly Dictionary<string, ToolDef> _tools = new(StringComparer.Ordinal);

    public void Add(ToolDef t)
    {
        lock (_lock)
            if (!_tools.TryAdd(t.Name, t)) throw new InvalidOperationException($"工具名称重复：{t.Name}");
    }

    public void Remove(string origin)
    {
        if (origin == BuiltIn) throw new InvalidOperationException("内置工具不能移除");
        lock (_lock)
            foreach (var n in _tools.Values.Where(t => t.Origin == origin).Select(t => t.Name).ToList()) _tools.Remove(n);
    }

    public IReadOnlyList<ToolDef> All { get { lock (_lock) return [.. _tools.Values]; } }
    internal ToolDef? Find(string name) { lock (_lock) return _tools.GetValueOrDefault(name); }
}

public sealed class UiRegistry : IUiRegistry
{
    private readonly object _lock = new();
    private readonly List<UiEntry> _entries = [];
    public event Action? Changed;

    public void Add(UiEntry e)
    {
        lock (_lock)
        {
            if (_entries.Any(x => x.Id == e.Id)) throw new InvalidOperationException($"入口重复：{e.Id}");
            _entries.Add(e);
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<UiEntry> Entries { get { lock (_lock) return [.. _entries.OrderBy(e => e.Order)]; } }
}

/// <summary>中英文文字。找不到时先用另一种语言，再显示键名，方便发现漏写。</summary>
public sealed partial class TextCatalog : ITextCatalog
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Dictionary<string, string>> _texts = new() { ["zh"] = [], ["en"] = [] };
    private string _lang = "zh";
    public event Action? Changed;

    public TextCatalog()
    {
        AddDictionary("zh", CoreText.Zh);
        AddDictionary("en", CoreText.En);
    }

    public string Language
    {
        get => _lang;
        set
        {
            if (!_texts.ContainsKey(value)) throw new ArgumentException("只支持 zh 和 en", nameof(value));
            if (_lang == value) return;
            _lang = value;
            Changed?.Invoke();
        }
    }

    public void AddDictionary(string lang, Uri dict)
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack; // 没有 Application 时也能识别 pack 地址
        var d = new ResourceDictionary { Source = dict };
        AddDictionary(lang, d.Keys.OfType<string>().Where(k => d[k] is string).ToDictionary(k => k, k => (string)d[k]));
    }

    public void AddDictionary(string lang, IReadOnlyDictionary<string, string> dict)
    {
        lock (_lock)
            foreach (var (k, v) in dict)
                if (!_texts[lang].TryAdd(k, v)) throw new InvalidOperationException($"文字键重复：{lang}/{k}");
        lock (_lock) _reverse.Remove(lang);
        Changed?.Invoke();
    }

    public string this[string key]
    {
        get
        {
            lock (_lock)
                return _texts[_lang].TryGetValue(key, out var v) || _texts[_lang == "zh" ? "en" : "zh"].TryGetValue(key, out v) ? v : key;
        }
    }

    public string Format(string key, params object?[] args) => string.Format(this[key], args);

    // ---------- 已经显示的文字换语言 ----------

    /// <summary>一句带 {0} 的文字。Parts 是固定的部分，比 Args 多一个；Weight 太小的（例如“{0} 秒”）容易认错，不用。</summary>
    private sealed record Template(string Key, string[] Parts, int[] Args, int Weight)
    {
        public string[]? Match(string s)
        {
            if (s.Length < Parts.Sum(p => p.Length) || !s.StartsWith(Parts[0], StringComparison.Ordinal) || !s.EndsWith(Parts[^1], StringComparison.Ordinal)) return null;
            var args = Enumerable.Repeat("", 10).ToArray();
            int at = Parts[0].Length, end = s.Length - Parts[^1].Length;
            for (int i = 0; i < Args.Length; i++)
            {
                int next = i == Args.Length - 1 ? end : s.IndexOf(Parts[i + 1], at, end - at, StringComparison.Ordinal);
                if (next <= at) return null; // 空的部分说明是另一句，例如“，上限 {0}”和“{0}，上限 {1}”
                args[Args[i]] = s[at..next];
                if (i < Args.Length - 1) at = next + Parts[i + 1].Length;
            }
            return args;
        }
    }

    private const int Clear = 3, ClearInside = 5;
    private readonly Dictionary<string, (Dictionary<string, string> Exact, List<Template> Templates)> _reverse = [];

    [GeneratedRegex(@"\{(\d)[^{}]*\}")] private static partial Regex Placeholder();
    [GeneratedRegex(@"[A-Za-z']+")] private static partial Regex Word();

    private (Dictionary<string, string> Exact, List<Template> Templates) Reverse(string lang)
    {
        if (_reverse.TryGetValue(lang, out var r)) return r;
        r = (new(StringComparer.Ordinal), []);
        foreach (var (key, text) in _texts[lang])
        {
            var holes = Placeholder().Matches(text);
            if (holes.Count == 0) { r.Exact.TryAdd(text, key); continue; }
            var parts = Placeholder().Replace(text, "\0").Split('\0');
            var solid = string.Concat(parts);
            int weight = 2 * Word().Count(solid) + Word().Replace(solid, "").Count(c => !char.IsWhiteSpace(c));
            if (weight >= Clear) r.Templates.Add(new(key, parts, [.. holes.Select(h => h.Groups[1].Value[0] - '0')], weight));
        }
        r.Templates.Sort((a, b) => b.Weight.CompareTo(a.Weight));
        return _reverse[lang] = r;
    }

    public string Again(string shown) { lock (_lock) return Again(shown, Clear, 0); }

    private string Again(string s, int clear, int depth)
    {
        if (s.Length == 0 || depth > 4 || Reverse(_lang).Exact.ContainsKey(s)) return s;
        var from = Reverse(_lang == "zh" ? "en" : "zh");
        if (from.Exact.TryGetValue(s, out var key)) return this[key];
        foreach (var t in from.Templates.TakeWhile(t => t.Weight >= clear))
            // 填进去的部分可能是用户写的，要更有把握才换
            if (t.Match(s) is { } args) return string.Format(this[t.Key], [.. args.Select(a => Again(a, ClearInside, depth + 1))]);
        return s.Contains('\n') ? string.Join('\n', s.Split('\n').Select(l => Again(l, clear, depth + 1))) : s;
    }
}

/// <summary>界面准备好之前的提示先保存，设置 Target 后依次显示。</summary>
public sealed class RelayNotifier : INotifier
{
    private readonly object _lock = new();
    private readonly List<Notice> _pending = [];
    private INotifier? _target;

    public INotifier? Target
    {
        get => _target;
        set
        {
            List<Notice> waiting;
            lock (_lock)
            {
                _target = value;
                if (value is null) return;
                waiting = [.. _pending];
                _pending.Clear();
            }
            foreach (var n in waiting) value.Show(n);
        }
    }

    public void Show(Notice n)
    {
        INotifier? t;
        lock (_lock)
        {
            t = _target;
            if (t is null) { _pending.Add(n); if (_pending.Count > 50) _pending.RemoveAt(0); }
        }
        t?.Show(n);
    }
}

public sealed class Sensing : ISensing
{
    private readonly object _lock = new();
    public SensingState State { get; private set; } = new(false, null, false, false);
    public event Action<SensingState>? Changed;

    private void Update(Func<SensingState, SensingState> f)
    {
        SensingState now;
        lock (_lock)
        {
            now = f(State);
            if (now == State) return;
            State = now;
        }
        Changed?.Invoke(now);
    }

    public void Set(bool seeing, string? window, bool hearing, bool uploading) => Update(_ => new(seeing, window, hearing, uploading));
    public void SetSeeing(bool seeing, string? window) => Update(s => s with { Seeing = seeing, Window = window });
    public void SetHearing(bool hearing, bool uploading) => Update(s => s with { Hearing = hearing, Uploading = uploading });
}
