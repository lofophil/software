using System.Text;
using System.Text.RegularExpressions;

namespace OmniDeck.Core.Assistant;

public enum ExplanationPart { Structure, Grammar, Words }

/// <param name="Translation">The Chinese translation. When the service did not keep to the agreed form, its whole answer.</param>
/// <param name="Parts">Empty when only a translation was asked for.</param>
public sealed record Explanation(string Translation, IReadOnlyList<(ExplanationPart Part, string Text)> Parts, bool IsComplete);

/// <summary>Brings answers into a form that can be shown as plain text.</summary>
public static partial class AnswerText
{
    /// <summary>The headings the service is told to use, see <see cref="AssistantRequests"/>.</summary>
    internal const string Translation = "译文", Structure = "句子结构", Grammar = "语法讲解", Words = "词语和表达";

    /// <summary>Services like to write Markdown even when asked not to. Its signs would only disturb here.</summary>
    public static string Clean(string answer)
    {
        var text = new StringBuilder();
        var blank = 0;
        foreach (var raw in answer.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) continue;
            line = HeadingSigns().Replace(line, "");
            line = BulletSign().Replace(line, "$1• ");
            line = line.Replace("**", "");
            blank = line.Length == 0 ? blank + 1 : 0;
            if (blank > 1) continue;
            text.Append(line).Append('\n');
        }
        return text.ToString().Trim('\n');
    }

    /// <summary>Divides an answer at the agreed headings.</summary>
    public static Explanation Split(string answer, bool isComplete)
    {
        var text = Clean(answer);
        var headings = Headings().Matches(text);
        var translation = "";
        var parts = new List<(ExplanationPart, string)>();
        for (var i = 0; i < headings.Count; i++)
        {
            var from = headings[i].Index + headings[i].Length;
            var words = text[from..(i + 1 < headings.Count ? headings[i + 1].Index : text.Length)].Trim();
            if (words.Length == 0) continue;
            switch (headings[i].Groups[1].Value)
            {
                case Translation: translation = Join(translation, words); break;
                case Structure: parts.Add((ExplanationPart.Structure, words)); break;
                case Grammar: parts.Add((ExplanationPart.Grammar, words)); break;
                default: parts.Add((ExplanationPart.Words, words)); break;
            }
        }
        if (translation.Length == 0) return new Explanation(text, [], isComplete); // nothing of the answer may get lost
        return new Explanation(Join(text[..headings[0].Index].Trim(), translation), parts, isComplete);
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : a + "\n\n" + b;

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+")]
    private static partial Regex HeadingSigns();

    [GeneratedRegex(@"^(\s*)[*-]\s+")]
    private static partial Regex BulletSign();

    [GeneratedRegex(@"^[ \t]*【(" + Translation + "|" + Structure + "|" + Grammar + "|" + Words + @")】[ \t]*[:：]?", RegexOptions.Multiline)]
    private static partial Regex Headings();
}
