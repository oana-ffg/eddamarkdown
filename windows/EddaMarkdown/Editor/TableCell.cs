using System.Text;
using EddaMarkdown.Core;
using ICSharpCode.AvalonEdit.Document;

namespace EddaMarkdown.Editor;

/// <summary>The visible text of a table cell: its source without the syntax, and with real line breaks.</summary>
internal sealed class TableCell
{
    private readonly MarkdownSpan span;

    /// <summary>The source offset of each visible character, and of the end of the cell.</summary>
    private readonly List<int> offsets = [];

    public TableCell(Analysis analysis, MarkdownSpan span, ITextSource source)
    {
        this.span = span;
        var inner = analysis.Within(span.Start, span.End).Where(s => s.Kind != SpanKind.TableCell).ToList();
        var text = new StringBuilder();
        // Where the visible text continues for every source offset.
        var visible = new int[span.End - span.Start + 1];
        var at = span.Start;
        foreach (var hidden in inner.Where(s => s.Kind is SpanKind.Marker or SpanKind.LineBreak))
        {
            Show(hidden.Start);
            if (hidden.Kind == SpanKind.LineBreak)
            {
                offsets.Add(at);
                text.Append('\n');
            }
            for (; at < hidden.End; at++)
            {
                visible[at - span.Start] = text.Length;
            }
        }
        Show(span.End);
        visible[at - span.Start] = text.Length;
        offsets.Add(at);

        Text = text.ToString();
        Styles = inner
            .Select(s => (Span: s, Start: visible[s.Start - span.Start], End: visible[s.End - span.Start]))
            .Where(s => s.Start < s.End)
            .ToList();

        void Show(int end)
        {
            for (; at < end; at++)
            {
                visible[at - span.Start] = text.Length;
                offsets.Add(at);
                text.Append(source.GetCharAt(at));
            }
        }
    }

    /// <summary>
    /// Whether every source line of a table is one row, so that a grid can stand in for exactly those lines.
    /// Only quote markers may come before the table on its first line.
    /// </summary>
    public static bool FitGrid(MarkdownSpan table, Analysis analysis, TextDocument document)
    {
        var (first, last) = (document.GetLineByOffset(table.Start), document.GetLineByOffset(table.End));
        // The line below the header has no cells.
        return last.LineNumber - first.LineNumber == table.A
            && document.GetText(first.Offset, table.Start - first.Offset).All(c => c is ' ' or '\t' or '>')
            && analysis.Within(table.Start, table.End)
                .Where(span => span.Kind == SpanKind.TableCell)
                .All(cell => document.GetLineByNumber(first.LineNumber + (cell.A == 0 ? 0 : cell.A + 1)) is var line
                    && line.Offset <= cell.Start && cell.End <= line.EndOffset);
    }

    public string Text { get; }

    /// <summary>The spans that style the cell, as ranges in <see cref="Text"/>.</summary>
    public IReadOnlyList<(MarkdownSpan Span, int Start, int End)> Styles { get; }

    public int Row => span.A;

    public int Column => span.B;

    public int Align => span.Align;

    public int SourceOffset(int index) => offsets[index];
}
