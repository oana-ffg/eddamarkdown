using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Document;

namespace EddaMarkdown.Editor;

/// <summary>A replacement in the source, and where the selection goes.</summary>
internal sealed class Edit(int start, int length, string text, int selectionStart, int selectionLength = 0)
{
    public int Start { get; } = start;
    public int Length { get; } = length;
    public string Text { get; } = text;
    public int SelectionStart { get; } = selectionStart;
    public int SelectionLength { get; } = selectionLength;
}

/// <summary>Markdown-aware edits, as plain functions of the text and selection. The Mac app has the same.</summary>
internal static class Edits
{
    private static readonly Regex Item = new(
        @"^(?<before>(?:[ \t]*>)*[ \t]*)(?<marker>[-*+]|(?<number>[0-9]{1,9})(?<sign>[.)]))(?<space>[ \t]+)(?<task>\[[ xX]\][ \t]+)?");

    private static readonly Regex Quote = new(@"^(?:[ \t]*>)+[ \t]?");

    /// <summary>The line break used in the text, or a plain one if it has none.</summary>
    public static string LineBreak(TextDocument document)
    {
        var first = document.Lines[0];
        return first.DelimiterLength == 0 ? "\n" : document.GetText(first.EndOffset, first.DelimiterLength);
    }

    /// <summary>Gives text from elsewhere the document's line breaks. NUL characters cannot be saved, so they go.</summary>
    public static string Adapt(string text, TextDocument document) =>
        TextUtilities.NormalizeNewLines(text.Replace("\0", ""), LineBreak(document));

    public static Edit Insert(string text, int start, int length) => new(start, length, text, start + text.Length);

    /// <summary>
    /// Return in a list or quote continues it, or ends it on an empty item. Null means a plain line break.
    /// </summary>
    public static Edit? NewLine(TextDocument document, int start, int length)
    {
        var line = document.GetLineByOffset(start);
        var content = document.GetText(line);
        var item = Item.Match(content);
        var prefix = item.Success ? item : Quote.Match(content);
        if (!prefix.Success || start < line.Offset + prefix.Length)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(content.Substring(prefix.Length)))
        {
            return new Edit(line.Offset, line.Length, "", line.Offset);
        }
        return Insert(LineBreak(document) + (item.Success ? NextItem(item) : prefix.Value), start, length);
    }

    /// <summary>Adds a mark around the selection, or removes it when it is already there.</summary>
    public static Edit Toggle(string mark, TextDocument document, int start, int length)
    {
        var selected = document.GetText(start, length);
        var (outerStart, outerLength) = (start - mark.Length, length + 2 * mark.Length);
        if (outerStart >= 0 && outerStart + outerLength <= document.TextLength
            && document.GetText(outerStart, outerLength) == mark + selected + mark
            && !IsPartOfLongerMark(mark, document, outerStart))
        {
            return new Edit(outerStart, outerLength, selected, outerStart, length);
        }
        return new Edit(start, length, mark + selected + mark, start + mark.Length, length);
    }

    /// <summary>Turns the selection into a link and puts the caret in the part to fill in.</summary>
    public static Edit Link(TextDocument document, int start, int length)
    {
        var selected = document.GetText(start, length);
        var isAddress = selected.StartsWith("https://", StringComparison.Ordinal)
            || selected.StartsWith("http://", StringComparison.Ordinal);
        var caret = isAddress || length == 0 ? 1 : length + 3;
        return new Edit(start, length, isAddress ? $"[]({selected})" : $"[{selected}]()", start + caret);
    }

    /// <summary>Moves list items one level in or out. Null when the selection does not start in a list.</summary>
    public static Edit? Indent(TextDocument document, int start, int length, bool outward)
    {
        var first = document.GetLineByOffset(start);
        var item = Item.Match(document.GetText(first));
        if (!item.Success)
        {
            return null;
        }
        // Content of a nested item has to line up with its parent's text.
        var step = item.Groups["marker"].Length + 1;
        var last = document.GetLineByOffset(start + length);
        if (last != first && last.Offset == start + length)
        {
            // The selection ends before this line.
            last = last.PreviousLine;
        }

        var result = new StringBuilder();
        var (newStart, newEnd, done) = (start, start + length, first.Offset);
        for (var line = first; line is not null && line.Offset <= last.Offset; line = line.NextLine)
        {
            if (line.Length == 0)
            {
                continue;
            }
            var spaces = outward ? document.GetText(line.Offset, Math.Min(step, line.Length)).TakeWhile(c => c == ' ').Count() : 0;
            result.Append(document.GetText(done, line.Offset - done)).Append(' ', outward ? 0 : step);
            done = line.Offset + spaces;
            newStart += Shift(start);
            newEnd += Shift(start + length);

            // How far a place in or after this line moves.
            int Shift(int place) => place < line.Offset ? 0 : outward ? -Math.Min(spaces, place - line.Offset) : step;
        }
        result.Append(document.GetText(done, last.EndOffset - done));
        return new Edit(first.Offset, last.EndOffset - first.Offset, result.ToString(), newStart, newEnd - newStart);
    }

    private static string NextItem(Match item)
    {
        var number = item.Groups["number"];
        var marker = number.Success
            ? (int.Parse(number.Value, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture) + item.Groups["sign"].Value
            : item.Groups["marker"].Value;
        return item.Groups["before"].Value + marker + item.Groups["space"].Value + (item.Groups["task"].Success ? "[ ] " : "");
    }

    /// <summary>In <c>**word**</c>, the inner <c>*</c> signs are not emphasis.</summary>
    private static bool IsPartOfLongerMark(string mark, TextDocument document, int outerStart)
    {
        bool IsStar(int offset) => offset >= 0 && document.GetCharAt(offset) == '*';
        return mark == "*" && IsStar(outerStart - 1) && !IsStar(outerStart - 2);
    }
}
