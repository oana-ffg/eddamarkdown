using System.Windows.Controls.Primitives;
using System.Windows.Input;
using EddaMarkdown.Core;
using EddaMarkdown.Ui;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>
/// Knows the structure of the document and which lines show their source, and redraws the lines
/// where either one changes.
/// </summary>
internal sealed class LivePreview
{
    private readonly TextArea textArea;
    private readonly TextView textView;

    /// <summary>The lines below the first line of every table that is drawn as a grid.</summary>
    private readonly List<CollapsedLineSection> grids = [];

    /// <summary>The source lines of the tables that can be drawn as a grid.</summary>
    private List<(DocumentLine First, DocumentLine Last)> tables = [];

    private TextDocument? document;
    private ITextSourceVersion? analyzedVersion;
    private int analyzedLength;
    private bool drewUnanalyzedLines;

    private DocumentLine? firstVisibleLine;
    private double firstVisibleTop;

    /// <summary>The first and last line that the caret or selection touches.</summary>
    private (int First, int Last) touched;

    public LivePreview(TextArea textArea)
    {
        this.textArea = textArea;
        textView = textArea.TextView;
        textArea.Caret.PositionChanged += (_, _) => OnSelectionMoved();
        textArea.SelectionChanged += (_, _) => OnSelectionMoved();
        // The text area handles this event itself, after which the selection is final.
        textArea.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, _) => OnSelectionMoved()), handledEventsToo: true);
    }

    public Analysis Analysis { get; private set; } = Analysis.Empty;

    public PreviewStyle Style { get; private set; } = new(Palette.Light);

    /// <summary>Must be called before the editor shows the document, so that it learns of edits first.</summary>
    public void Attach(TextDocument newDocument)
    {
        if (document is not null)
        {
            document.UpdateStarted -= OnEditing;
            document.UpdateFinished -= OnEdited;
        }
        document = newDocument;
        document.UpdateStarted += OnEditing;
        document.UpdateFinished += OnEdited;
        grids.Clear();
        touched = default;
        Analyze();
    }

    public void SetPalette(Palette palette)
    {
        Style = new PreviewStyle(palette);
        textView.Redraw();
    }

    /// <summary>Whether the analysis belongs to the current text. It does not in the middle of an edit.</summary>
    public bool IsCurrent()
    {
        var isCurrent = ReferenceEquals(document?.Version, analyzedVersion);
        drewUnanalyzedLines |= !isCurrent;
        return isCurrent;
    }

    /// <summary>The last line of the grid that starts on a line, or null if no grid does.</summary>
    public DocumentLine? GridEnd(DocumentLine firstLine) =>
        grids.FirstOrDefault(grid => grid.Start?.PreviousLine == firstLine)?.End;

    /// <summary>Whether a line shows its source. A table shows all of it when any line is touched.</summary>
    public bool IsRevealed(DocumentLine line) =>
        (line.LineNumber >= touched.First && line.LineNumber <= touched.Last)
        || Analysis.Touching(line.Offset, line.EndOffset).Any(span => span.Kind == SpanKind.Table);

    /// <summary>Shows the source of the lines that the caret or selection touches, and only of those.</summary>
    public void Reveal()
    {
        if (document is null || textView.Document != document || !ReferenceEquals(document.Version, analyzedVersion))
        {
            return;
        }
        var lines = TouchedLines(document);
        if (lines == touched)
        {
            return;
        }
        if (!textView.VisualLinesValid)
        {
            Show(lines);
            return;
        }

        // Lines above the caret can change their height. The line that the user looks at stays in place.
        var line = document.GetLineByNumber(textArea.Caret.Line);
        var grid = grids.FirstOrDefault(g => g.Start?.Offset <= line.Offset && line.Offset <= g.End?.Offset);
        line = grid?.Start.PreviousLine ?? line;
        var before = textView.GetVisualTopByDocumentLine(line.LineNumber);
        Show(lines);
        textView.EnsureVisualLines();
        ScrollBy(textView.GetVisualTopByDocumentLine(line.LineNumber) - before);
    }

    private void OnSelectionMoved()
    {
        // While the mouse selects, lines that change their size would move away from the pointer.
        if (Mouse.LeftButton == MouseButtonState.Released)
        {
            Reveal();
        }
    }

    private void OnEditing(object sender, EventArgs e)
    {
        firstVisibleLine = textView.GetDocumentLineByVisualTop(textView.VerticalOffset);
        firstVisibleTop = textView.GetVisualTopByDocumentLine(firstVisibleLine.LineNumber);
    }

    private void OnEdited(object sender, EventArgs e)
    {
        var (earlier, earlierLength) = (Analysis, analyzedLength);
        var (editStart, editEnd) = EditedRange(analyzedVersion!.GetChangesTo(document!.Version));
        Analyze();
        if (Analysis.ChangedSince(earlier, editStart, editEnd, analyzedLength - earlierLength) is var (start, end))
        {
            textView.Redraw(start, end - start);
        }
        if (drewUnanalyzedLines)
        {
            drewUnanalyzedLines = false;
            textView.Redraw();
        }
        Show(TouchedLines(document));
        if (firstVisibleLine is { IsDeleted: false })
        {
            // An edit above the view, such as one by another program, does not move what is in view.
            ScrollBy(textView.GetVisualTopByDocumentLine(firstVisibleLine.LineNumber) - firstVisibleTop);
        }
    }

    /// <summary>The range of the current text that covers a series of edits.</summary>
    private static (int Start, int End) EditedRange(IEnumerable<TextChangeEventArgs> changes)
    {
        var (start, end) = (int.MaxValue, 0);
        foreach (var change in changes)
        {
            start = Math.Min(start, change.Offset);
            end = Math.Max(end, change.Offset + change.RemovalLength) + change.InsertionLength - change.RemovalLength;
        }
        return (start, end);
    }

    private void Analyze()
    {
        Analysis = EddaCore.Analyze(document!.Text);
        (analyzedVersion, analyzedLength) = (document.Version, document.TextLength);
        tables = [.. from table in Analysis.OfKind(SpanKind.Table)
            where TableCell.FitGrid(table, Analysis, document)
            select (document.GetLineByOffset(table.Start), document.GetLineByOffset(table.End))];
    }

    private void Show((int First, int Last) lines)
    {
        if (lines != touched)
        {
            Redraw(touched);
            touched = lines;
            Redraw(touched);
        }
        UpdateGrids();
    }

    private void Redraw((int First, int Last) lines)
    {
        var last = document!.GetLineByNumber(Math.Min(Math.Max(lines.Last, 1), document.LineCount));
        var first = document.GetLineByNumber(Math.Min(Math.Max(lines.First, 1), document.LineCount));
        textView.Redraw(first.Offset, last.EndOffset - first.Offset);
    }

    private (int First, int Last) TouchedLines(TextDocument text)
    {
        var caret = textArea.Caret.Line;
        if (textArea.Selection.IsEmpty)
        {
            return (caret, caret);
        }
        var selection = textArea.Selection.SurroundingSegment;
        return (
            Math.Min(caret, text.GetLineByOffset(selection.Offset).LineNumber),
            Math.Max(caret, text.GetLineByOffset(selection.EndOffset).LineNumber));
    }

    private void ScrollBy(double distance)
    {
        if (Math.Abs(distance) > 0.5)
        {
            ((IScrollInfo)textView).SetVerticalOffset(
                Math.Max(0, textView.VerticalOffset + distance));
        }
    }

    /// <summary>Collapses the source lines of every table that nothing touches, to make room for its grid.</summary>
    private void UpdateGrids()
    {
        var wanted = tables
            .Where(table => table.Last.LineNumber < touched.First || table.First.LineNumber > touched.Last)
            .ToList();
        for (var i = grids.Count - 1; i >= 0; i--)
        {
            var (start, end) = (grids[i].Start, grids[i].End);
            if (start is not null && wanted.Remove((start.PreviousLine, end)))
            {
                continue;
            }
            if (start is not null)
            {
                Redraw((start.LineNumber - 1, end.LineNumber));
            }
            grids[i].Uncollapse();
            grids.RemoveAt(i);
        }
        foreach (var (first, last) in wanted)
        {
            grids.Add(textView.CollapseLines(first.NextLine, last));
            Redraw((first.LineNumber, last.LineNumber));
        }
    }
}
