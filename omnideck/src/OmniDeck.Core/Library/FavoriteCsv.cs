using System.Globalization;
using System.Text;

namespace OmniDeck.Core.Library;

/// <summary>Writes favourites as a CSV file that Excel opens correctly: UTF-8 with a byte order mark, CRLF, RFC 4180 quotes.</summary>
public static class FavoriteCsv
{
    /// <summary>Title, address, tags, note, text, site, account, time saved.</summary>
    public const int ColumnCount = 8;

    /// <summary>
    /// Writes a new file first and then puts it in place, so an existing file stays as it was when anything fails.
    /// </summary>
    /// <exception cref="IOException">The file is open in another program, or the disk is full.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or file cannot be written.</exception>
    public static void Write(string file, IReadOnlyList<string> headers, IEnumerable<Favorite> favorites, Func<Favorite, string> accountName)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(headers.Count, ColumnCount);
        var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var writer = new StreamWriter(temporary, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                writer.Write(Row(headers));
                foreach (var f in favorites)
                    writer.Write(Row([f.Title, f.Url, f.Tags, f.Note, f.Text, f.Site, accountName(f),
                        f.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)]));
            }
            File.Move(temporary, file, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static string Row(IEnumerable<string> fields) => string.Join(',', fields.Select(Field)) + "\r\n";

    private static string Field(string value)
    {
        // Excel would run these as a formula. Page titles come from strangers.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
