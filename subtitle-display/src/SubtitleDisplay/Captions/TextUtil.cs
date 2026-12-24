using System;
using System.Collections.Generic;

namespace SubtitleDisplay.Captions
{
    public static class TextUtil
    {
        /// <summary>Characters that may break anywhere (Chinese / Japanese, full-width punctuation).</summary>
        public static bool IsCjk(char c) =>
            (c >= 0x2E80 && c <= 0x9FFF) ||   // CJK radicals, kana, ideographs, CJK punctuation
            (c >= 0xF900 && c <= 0xFAFF) ||
            (c >= 0xFE30 && c <= 0xFE4F) ||
            (c >= 0xFF00 && c <= 0xFFEF);

        public static bool IsRtl(string s)
        {
            foreach (char c in s)
                if ((c >= 0x0590 && c <= 0x08FF) || (c >= 0xFB1D && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF)) return true;
            return false;
        }

        /// <summary>Characters that must not start a line.</summary>
        static bool NoLineStart(char c) => "，。、；：！？）」』》〉】”’,.;:!?)]}%…·".IndexOf(c) >= 0;

        /// <summary>Greedy word wrap. <paramref name="measure"/> returns the width of a string.</summary>
        public static List<(int Start, int Length)> Wrap(string text, double maxWidth, Func<string, double> measure)
        {
            var lines = new List<(int, int)>();
            var tokens = Tokenize(text);
            if (tokens.Count == 0) return lines;

            int lineStart = tokens[0].Start, lineEnd = tokens[0].End;
            for (int i = 1; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (measure(text.Substring(lineStart, t.End - lineStart)) <= maxWidth)
                {
                    lineEnd = t.End;
                }
                else
                {
                    AddLine(text, lineStart, lineEnd, maxWidth, measure, lines);
                    lineStart = t.Start;
                    lineEnd = t.End;
                }
            }
            AddLine(text, lineStart, lineEnd, maxWidth, measure, lines);
            return lines;
        }

        static void AddLine(string text, int start, int end, double maxWidth, Func<string, double> measure, List<(int, int)> lines)
        {
            // a single over-long word: hard-break by characters
            if (measure(text.Substring(start, end - start)) <= maxWidth || end - start <= 1)
            {
                lines.Add((start, end - start));
                return;
            }
            int s = start;
            for (int i = start; i < end;)
            {
                int next = i + System.Globalization.StringInfo.GetNextTextElementLength(text.AsSpan(i));
                if (i > s && measure(text.Substring(s, next - s)) > maxWidth)
                {
                    lines.Add((s, i - s));
                    s = i;
                }
                i = next;
            }
            if (end > s) lines.Add((s, end - s));
        }

        static List<(int Start, int End)> Tokenize(string text)
        {
            var list = new List<(int, int)>();
            int i = 0, n = text.Length;
            while (i < n)
            {
                if (char.IsWhiteSpace(text[i])) { i++; continue; }
                int start = i;
                if (IsCjk(text[i]))
                {
                    i++;
                }
                else
                {
                    while (i < n && !char.IsWhiteSpace(text[i]) && !IsCjk(text[i])) i++;
                }
                // keep closing punctuation with the token before it
                while (i < n && NoLineStart(text[i])) i++;
                if (list.Count > 0 && NoLineStart(text[start]) && list[^1].Item2 == start)
                {
                    list[^1] = (list[^1].Item1, i);
                    continue;
                }
                list.Add((start, i));
            }
            return list;
        }
    }
}
