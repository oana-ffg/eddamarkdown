using System.Globalization;
using System.IO;

namespace EddaMarkdown.Files;

/// <summary>A file that quick open can find.</summary>
/// <param name="file">The full path.</param>
/// <param name="label">The path below the project folder, starting with that folder's name.</param>
internal sealed class QuickOpenEntry(string file, string label)
{
    public string File { get; } = file;
    public string Label { get; } = label;

    /// <summary>Lists the files of all project folders.</summary>
    public static List<QuickOpenEntry> Find(
        IEnumerable<string> folders, List<string> unreadable, CancellationToken cancellation) =>
        [.. from folder in folders
            let start = (Path.GetDirectoryName(folder)?.TrimEnd('\\').Length + 1) ?? 0
            from file in FolderContents.FindFiles(folder, unreadable, cancellation)
            select new QuickOpenEntry(file, file.Substring(start))];

    /// <summary>
    /// The entries whose label has every word of the query. Matches in the file name come first, then short paths.
    /// </summary>
    public static IEnumerable<QuickOpenEntry> Filter(IEnumerable<QuickOpenEntry> entries, string query)
    {
        var words = query.Split([' '], StringSplitOptions.RemoveEmptyEntries);
        return entries
            .Where(entry => words.All(word => Has(entry.Label, word)))
            .OrderByDescending(entry => words.All(word => Has(Path.GetFileName(entry.File), word)))
            .ThenBy(entry => entry.Label.Length);
    }

    private static bool Has(string text, string word) =>
        CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}
