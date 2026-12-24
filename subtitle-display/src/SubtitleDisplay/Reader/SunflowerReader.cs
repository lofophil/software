using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Interop.UIAutomationClient;

namespace SubtitleDisplay.Reader
{
    /// <summary>
    /// New paragraphs behind ones that stayed on the page, and the length of their text. Count 0: no such evidence, because
    /// every paragraph is new, only the last one grew, or this is another source.
    /// </summary>
    public readonly record struct Appended(int Count, int Length);
    /// <summary>Latest text of one panel (Transcript or Translation) on the Sunflower page.</summary>
    public sealed record PanelSnapshot(bool Found, string ParagraphId, string Text, string Language, Appended Added = default)
    {
        public static readonly PanelSnapshot Empty = new(false, "", "", "");
    }

    public sealed record ReaderStatus(bool Connected, string Browser, string Url, PanelSnapshot Transcript, PanelSnapshot Translation, string Message)
    {
        public static readonly ReaderStatus NotFound = new(false, "", "", PanelSnapshot.Empty, PanelSnapshot.Empty, "Msg_Searching");
    }

    /// <summary>
    /// Reads the Sunflower speaker page (app.sunflowerai.io) from Chrome / Edge using Windows UI Automation.
    /// Strictly read-only: it never clicks, types, injects scripts or changes the browser.
    /// </summary>
    public sealed class SunflowerReader : IDisposable
    {
        // UIA ids
        const int UIA_ValueValuePropertyId = 30045;
        const int UIA_NamePropertyId = 30005;
        const int UIA_ControlTypePropertyId = 30003;
        const int UIA_ButtonControlTypeId = 50000;
        const int UIA_ComboBoxControlTypeId = 50003;
        const int UIA_HyperlinkControlTypeId = 50005;
        const int UIA_TextControlTypeId = 50020;
        const int UIA_DocumentControlTypeId = 50030;

        const string ParagraphClass = "transcript-text";

        static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
        {
            "Waiting for speech...", "Waiting for translations...", "Connecting...",
            "Transcript content will appear here...", "Translation will appear here when session starts...",
        };

        readonly string _urlMatch;
        readonly int _pollMs;
        Thread? _thread;
        volatile bool _stop;
        volatile ReaderStatus _status = ReaderStatus.NotFound;

        IUIAutomation? _uia;
        IUIAutomationTreeWalker? _walker;

        // cached page elements
        IUIAutomationElement? _doc;
        IntPtr _docWindow;
        string _browser = "";
        IUIAutomationElement? _transcriptBox;
        IUIAutomationElement? _translationBox;
        IUIAutomationElement? _languageCombo;
        DateTime _lastLayoutScan = DateTime.MinValue;
        DateTime _lastWindowScan = DateTime.MinValue;

        public SunflowerReader(string urlMatch, int pollMs = 120)
        {
            _urlMatch = string.IsNullOrWhiteSpace(urlMatch) ? "sunflowerai.io" : urlMatch;
            _pollMs = pollMs;
        }

        public ReaderStatus Status => _status;

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "SunflowerReader" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            _thread?.Join(1500);
        }

        void Run()
        {
            try
            {
                _uia = new CUIAutomation8();
                _walker = _uia.RawViewWalker;
            }
            catch (Exception)
            {
                Log.Event(LogCode.Reader);
                _status = ReaderStatus.NotFound with { Message = "Msg_UiaFailed" };
                return;
            }

            while (!_stop)
            {
                var started = Environment.TickCount64;
                try
                {
                    Poll();
                }
                catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is ArgumentException || ex is NullReferenceException || ex is InvalidCastException)
                {
                    // element went stale (tab switched / page reloaded) -> re-acquire next round
                    ResetPage();
                    _status = ReaderStatus.NotFound;
                }
                catch (Exception)
                {
                    Log.Event(LogCode.Reader);
                    ResetPage();
                    _status = ReaderStatus.NotFound with { Message = "Msg_Retry" };
                }
                var spent = (int)(Environment.TickCount64 - started);
                Thread.Sleep(Math.Max(30, _pollMs - spent));
            }
        }

        void ResetPage()
        {
            _doc = null; _docWindow = IntPtr.Zero; _browser = "";
            _transcriptBox = _translationBox = _languageCombo = null;
        }

        void Poll()
        {
            var now = DateTime.UtcNow;

            // 1. make sure we still have the Sunflower document
            if (_doc != null)
            {
                string url = GetValue(_doc);
                if (!NativeMethods.IsWindow(_docWindow) || RoomUrl.Parse(url) == null)
                    ResetPage();
            }
            if (_doc == null)
            {
                if ((now - _lastWindowScan).TotalMilliseconds < 1500) return;
                _lastWindowScan = now;
                FindDocument();
                if (_doc == null)
                {
                    _status = ReaderStatus.NotFound;
                    return;
                }
                _lastLayoutScan = DateTime.MinValue;
            }

            // 2. locate the two panels (re-check periodically: panels can be collapsed / re-rendered)
            // (a full scan of a long transcript is slow, so only when something is missing; stale elements trigger a re-scan anyway)
            double every = _transcriptBox == null ? 2 : _translationBox == null ? 5 : 60;
            bool needLayout = (now - _lastLayoutScan).TotalSeconds > every;
            if (needLayout)
            {
                _lastLayoutScan = now;
                FindPanels();
            }

            // 3. read the newest paragraph of each panel
            var tr = ReadPanel(_transcriptBox, "");
            string lang = "";
            if (_languageCombo != null)
            {
                try { lang = GetValue(_languageCombo); if (lang.Length == 0) lang = _languageCombo.CurrentName ?? ""; }
                catch (COMException) { _languageCombo = null; }
            }
            var tl = ReadPanel(_translationBox, lang);

            string msg = !tr.Found ? "Msg_NoTranscript"
                       : !tl.Found ? "Msg_NoTranslation"
                       : "Msg_Connected";
            _status = new ReaderStatus(true, _browser, SafeValue(_doc), tr, tl, msg);
        }

        PanelSnapshot ReadPanel(IUIAutomationElement? box, string lang)
        {
            if (box == null) return PanelSnapshot.Empty;
            // throws COMException when stale -> handled by caller (forces re-scan)
            int budget = 400;
            var para = FindLastParagraph(box, 0, ref budget);
            if (para == null) return new PanelSnapshot(true, "", "", lang);
            string text = CollectText(para);
            string id = RuntimeId(para);
            return new PanelSnapshot(true, id, text, lang);
        }

        // ---------- document discovery ----------

        void FindDocument()
        {
            foreach (var (hwnd, proc) in NativeMethods.EnumBrowserWindows())
            {
                IUIAutomationElement win;
                try { win = _uia!.ElementFromHandle(hwnd); } catch (COMException) { continue; }
                var doc = FindDocIn(win, 0);
                if (doc != null)
                {
                    _doc = doc;
                    _docWindow = hwnd;
                    _browser = proc.Equals("msedge", StringComparison.OrdinalIgnoreCase) ? "Microsoft Edge" : "Google Chrome";
                    return;
                }
            }
        }

        IUIAutomationElement? FindDocIn(IUIAutomationElement el, int depth)
        {
            if (depth > 12) return null;
            var child = _walker!.GetFirstChildElement(el);
            int guard = 0;
            while (child != null && guard++ < 200)
            {
                int ct;
                try { ct = child.CurrentControlType; } catch (COMException) { ct = 0; }
                if (ct == UIA_DocumentControlTypeId)
                {
                    string v = GetValue(child);
                    if (v.Contains(_urlMatch, StringComparison.OrdinalIgnoreCase) && RoomUrl.Parse(v) != null) return child;
                    // other web documents: do not descend into page content (expensive)
                    if (v.StartsWith("http", StringComparison.OrdinalIgnoreCase) || v.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || v.StartsWith("chrome", StringComparison.OrdinalIgnoreCase) || v.StartsWith("edge", StringComparison.OrdinalIgnoreCase))
                    {
                        child = _walker.GetNextSiblingElement(child);
                        continue;
                    }
                }
                var r = FindDocIn(child, depth + 1);
                if (r != null) return r;
                child = _walker.GetNextSiblingElement(child);
            }
            return null;
        }

        // ---------- panel discovery ----------

        void FindPanels()
        {
            var doc = _doc!;
            _transcriptBox = FindBoxAfterHeading(doc, "Transcript", out _);
            _translationBox = FindBoxAfterHeading(doc, "Translation", out _languageCombo);
        }

        IUIAutomationElement? FindBoxAfterHeading(IUIAutomationElement doc, string heading, out IUIAutomationElement? combo)
        {
            combo = null;
            var cond = _uia!.CreateAndCondition(
                _uia.CreatePropertyCondition(UIA_NamePropertyId, heading),
                _uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_TextControlTypeId));
            var all = doc.FindAll(TreeScope.TreeScope_Descendants, cond);
            if (all == null) return null;
            for (int i = 0; i < all.Length; i++)
            {
                var h = all.GetElement(i);
                // walk siblings after the heading (and after its ancestors) until a content container is found
                var el = h;
                for (int up = 0; up < 4 && el != null; up++)
                {
                    var sib = _walker!.GetNextSiblingElement(el);
                    int guard = 0;
                    while (sib != null && guard++ < 20)
                    {
                        int ct = sib.CurrentControlType;
                        if (ct == UIA_ComboBoxControlTypeId) { combo ??= sib; }
                        else if (ct != UIA_ButtonControlTypeId && ct != UIA_TextControlTypeId && ct != UIA_HyperlinkControlTypeId)
                        {
                            // a group of buttons (header toolbar) is not the content area
                            if (!IsToolbar(sib, ref combo)) return sib;
                        }
                        sib = _walker.GetNextSiblingElement(sib);
                    }
                    el = _walker.GetParentElement(el);
                    if (el != null && el.CurrentControlType == UIA_DocumentControlTypeId) break;
                }
            }
            return null;
        }

        bool IsToolbar(IUIAutomationElement el, ref IUIAutomationElement? combo)
        {
            bool hasControls = false;
            var c = _walker!.GetFirstChildElement(el);
            int guard = 0;
            while (c != null && guard++ < 20)
            {
                int ct = c.CurrentControlType;
                if (ct == UIA_ComboBoxControlTypeId) { combo ??= c; hasControls = true; }
                else if (ct == UIA_ButtonControlTypeId) hasControls = true;
                else if ((c.CurrentClassName ?? "").IndexOf(ParagraphClass, StringComparison.Ordinal) >= 0) return false;
                c = _walker.GetNextSiblingElement(c);
            }
            return hasControls;
        }

        // ---------- content reading ----------

        IUIAutomationElement? FindLastParagraph(IUIAutomationElement el, int depth, ref int budget)
        {
            var child = _walker!.GetLastChildElement(el);
            while (child != null && budget-- > 0)
            {
                string cls = child.CurrentClassName ?? "";
                if (cls.IndexOf(ParagraphClass, StringComparison.Ordinal) >= 0) return child;
                if (depth < 10)
                {
                    var r = FindLastParagraph(child, depth + 1, ref budget);
                    if (r != null) return r;
                }
                child = _walker.GetPreviousSiblingElement(child);
            }
            return null;
        }

        IUIAutomationCacheRequest? _textCache;

        string CollectText(IUIAutomationElement para)
        {
            var sb = new StringBuilder();
            int budget = 2000;
            // one cross-process call for the whole paragraph (names + types of every descendant)
            if (_textCache == null)
            {
                _textCache = _uia!.CreateCacheRequest();
                _textCache.AddProperty(UIA_NamePropertyId);
                _textCache.AddProperty(UIA_ControlTypePropertyId);
                _textCache.TreeScope = TreeScope.TreeScope_Subtree;
                _textCache.TreeFilter = _uia.RawViewCondition;
            }
            try
            {
                var cached = para.BuildUpdatedCache(_textCache);
                CollectCachedText(cached, sb, 0, ref budget);
            }
            catch (COMException)
            {
                sb.Clear();
                budget = 600;
                CollectLeafText(para, sb, 0, ref budget);
            }
            if (sb.Length == 0) sb.Append(para.CurrentName ?? "");
            var s = sb.ToString().Replace('\n', ' ').Replace('\r', ' ').Trim();
            return Placeholders.Contains(s) ? "" : s;
        }

        static void CollectCachedText(IUIAutomationElement el, StringBuilder sb, int depth, ref int budget)
        {
            var kids = el.GetCachedChildren();
            if (kids == null) return;
            for (int i = 0; i < kids.Length && budget-- > 0; i++)
            {
                var child = kids.GetElement(i);
                var grand = depth < 8 ? child.GetCachedChildren() : null;
                if (grand == null || grand.Length == 0)
                {
                    if (child.CachedControlType == UIA_TextControlTypeId) sb.Append(child.CachedName);
                }
                else CollectCachedText(child, sb, depth + 1, ref budget);
            }
        }

        void CollectLeafText(IUIAutomationElement el, StringBuilder sb, int depth, ref int budget)
        {
            var child = _walker!.GetFirstChildElement(el);
            while (child != null && budget-- > 0)
            {
                var grand = depth < 8 ? _walker.GetFirstChildElement(child) : null;
                if (grand == null)
                {
                    if (child.CurrentControlType == UIA_TextControlTypeId)
                        sb.Append(child.CurrentName);
                }
                else
                {
                    CollectLeafText(child, sb, depth + 1, ref budget);
                }
                child = _walker.GetNextSiblingElement(child);
            }
        }

        // ---------- helpers ----------

        static string GetValue(IUIAutomationElement el)
        {
            try
            {
                object v = el.GetCurrentPropertyValue(UIA_ValueValuePropertyId);
                return v as string ?? "";
            }
            catch (COMException) { return ""; }
        }

        static string SafeValue(IUIAutomationElement? el) => el == null ? "" : GetValue(el);

        static string RuntimeId(IUIAutomationElement el)
        {
            try
            {
                if (el.GetRuntimeId() is int[] ids) return string.Join(".", ids);
            }
            catch (COMException) { }
            return "";
        }
    }
}
