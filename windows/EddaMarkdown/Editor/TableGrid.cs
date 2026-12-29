using System.Windows;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using EddaMarkdown.Core;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>A table laid out for a certain width.</summary>
internal sealed class TableGrid
{
    private const double PaddingX = 10;
    private const double PaddingY = 5;

    private readonly PreviewStyle style;
    private readonly List<PlacedCell> cells = [];
    private readonly double[] columns;
    private readonly double[] rows;

    public TableGrid(
        IReadOnlyList<TableCell> content,
        int rowCount,
        int columnCount,
        VisualLineElementTextRunProperties text,
        PreviewStyle style,
        TextFormatter formatter,
        double availableWidth)
    {
        this.style = style;
        var header = text.Clone();
        PreviewStyle.SetFont(header, weight: FontWeights.SemiBold);
        var sources = content.Select(cell => new CellSource(cell, cell.Row == 0 ? header : text, style)).ToList();

        var smallest = new double[columnCount];
        var natural = new double[columnCount];
        foreach (var source in sources)
        {
            var (low, high) = source.MeasureWidth(formatter);
            var column = source.Cell.Column;
            smallest[column] = Math.Max(smallest[column], low + 2 * PaddingX);
            natural[column] = Math.Max(natural[column], high + 2 * PaddingX);
        }
        columns = Edges(ColumnWidths.Fit(smallest, natural, Math.Floor(availableWidth) - 1));

        var heights = new double[rowCount];
        foreach (var source in sources)
        {
            var (row, column) = (source.Cell.Row, source.Cell.Column);
            var width = Math.Max(columns[column + 1] - columns[column] - 2 * PaddingX, 1);
            var placed = new PlacedCell(source, formatter, width);
            cells.Add(placed);
            heights[row] = Math.Max(heights[row], placed.Height + 2 * PaddingY);
        }
        rows = Edges(heights);
    }

    public Size Size => new(columns[columns.Length - 1] + 1, rows[rows.Length - 1] + 1);

    public void Draw(DrawingContext drawing, Point origin)
    {
        var (width, height) = (columns[columns.Length - 1], rows[rows.Length - 1]);
        drawing.DrawRectangle(style.Palette.CodeBackground, null, new Rect(origin, new Size(width, rows[1])));
        foreach (var cell in cells)
        {
            cell.Draw(drawing, origin + (Vector)TopLeft(cell), style.Palette.CodeBackground);
        }
        foreach (var x in columns)
        {
            drawing.DrawRectangle(style.Palette.Border, null, new Rect(origin.X + x, origin.Y, 1, height + 1));
        }
        foreach (var y in rows)
        {
            drawing.DrawRectangle(style.Palette.Border, null, new Rect(origin.X, origin.Y + y, width + 1, 1));
        }
    }

    /// <summary>
    /// Returns the source offset of the character at a point, if there is one, and of the closest place for the caret.
    /// </summary>
    public (int? Character, int Caret) SourceOffsets(Point point)
    {
        var (row, column) = (Interval(rows, point.Y), Interval(columns, point.X));
        var cell = cells.First(c => c.Source.Cell.Row == row && c.Source.Cell.Column == column);
        return cell.SourceOffsets(point - (Vector)TopLeft(cell));
    }

    private Point TopLeft(PlacedCell cell) =>
        new(columns[cell.Source.Cell.Column] + PaddingX, rows[cell.Source.Cell.Row] + PaddingY);

    /// <summary>The positions of the lines between cells, on whole pixels.</summary>
    private static double[] Edges(double[] sizes)
    {
        var edges = new double[sizes.Length + 1];
        for (var i = 0; i < sizes.Length; i++)
        {
            edges[i + 1] = Math.Floor(edges[i] + sizes[i]);
        }
        return edges;
    }

    private static int Interval(double[] edges, double position)
    {
        var index = 0;
        while (index < edges.Length - 2 && position >= edges[index + 1])
        {
            index++;
        }
        return index;
    }

    /// <summary>Wrapped lines of one cell.</summary>
    private sealed class PlacedCell
    {
        private readonly List<TextLine> lines = [];

        public PlacedCell(CellSource source, TextFormatter formatter, double width)
        {
            Source = source;
            TextLineBreak? lineBreak = null;
            for (var at = 0; at <= source.Cell.Text.Length; at += lines[lines.Count - 1].Length)
            {
                var line = formatter.FormatLine(source, at, width, source.Paragraph, lineBreak);
                lines.Add(line);
                lineBreak = line.GetTextLineBreak();
            }
            Height = lines.Sum(line => line.Height);
        }

        public CellSource Source { get; }

        public double Height { get; }

        public void Draw(DrawingContext drawing, Point origin, Brush codeBackground)
        {
            var start = 0;
            foreach (var line in lines)
            {
                foreach (var (_, from, to) in Source.Cell.Styles.Where(s => s.Span.Kind == SpanKind.Code))
                {
                    var (first, last) = (Math.Max(from, start), Math.Min(to, start + line.Length));
                    if (first < last)
                    {
                        foreach (var bounds in line.GetTextBounds(first, last - first))
                        {
                            var box = Rect.Offset(bounds.Rectangle, (Vector)origin);
                            box.Inflate(2, 0);
                            drawing.DrawRoundedRectangle(codeBackground, null, box, 3, 3);
                        }
                    }
                }
                line.Draw(drawing, origin, InvertAxes.None);
                origin.Y += line.Height;
                start += line.Length;
            }
        }

        public (int? Character, int Caret) SourceOffsets(Point point)
        {
            var isOnText = point.Y >= 0 && point.Y < Height;
            var index = 0;
            while (index < lines.Count - 1 && point.Y >= lines[index].Height)
            {
                point.Y -= lines[index].Height;
                index++;
            }
            var line = lines[index];
            isOnText &= point.X >= line.Start && point.X < line.Start + line.Width;
            var hit = line.GetCharacterHitFromDistance(point.X);
            var last = Source.Cell.Text.Length;
            return (isOnText ? Source.Cell.SourceOffset(Math.Min(hit.FirstCharacterIndex, last)) : null,
                Source.Cell.SourceOffset(Math.Min(hit.FirstCharacterIndex + hit.TrailingLength, last)));
        }
    }

    /// <summary>Feeds the styled text of a cell to the text formatter.</summary>
    private sealed class CellSource(TableCell cell, VisualLineElementTextRunProperties text, PreviewStyle style) : TextSource
    {
        public TableCell Cell { get; } = cell;

        public TextParagraphProperties Paragraph { get; } = new CellParagraph(text, cell.Align);

        /// <summary>The width of the longest word and of the longest line.</summary>
        public (double Smallest, double Natural) MeasureWidth(TextFormatter formatter)
        {
            var (smallest, natural) = (0.0, 0.0);
            for (var start = 0; start <= Cell.Text.Length; start = LineEnd(start) + 1)
            {
                var width = formatter.FormatMinMaxParagraphWidth(this, start, Paragraph);
                smallest = Math.Max(smallest, Math.Ceiling(width.MinWidth));
                natural = Math.Max(natural, Math.Ceiling(width.MaxWidth));
            }
            return (smallest, natural);
        }

        public override TextRun GetTextRun(int textSourceCharacterIndex)
        {
            var start = textSourceCharacterIndex;
            if (start >= Cell.Text.Length)
            {
                return new TextEndOfParagraph(1);
            }
            if (Cell.Text[start] == '\n')
            {
                return new TextEndOfLine(1);
            }
            var end = LineEnd(start);
            var properties = text.Clone();
            foreach (var (span, from, to) in Cell.Styles)
            {
                if (from <= start && start < to)
                {
                    style.Apply(properties, span);
                    end = Math.Min(end, to);
                }
                else if (start < from)
                {
                    end = Math.Min(end, from);
                }
            }
            return new TextCharacters(Cell.Text, start, end - start, properties);
        }

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int textSourceCharacterIndexLimit)
        {
            var range = new CharacterBufferRange(Cell.Text, 0, Math.Min(textSourceCharacterIndexLimit, Cell.Text.Length));
            return new(range.Length, new CultureSpecificCharacterBufferRange(text.CultureInfo, range));
        }

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int textSourceCharacterIndex) =>
            textSourceCharacterIndex;

        private int LineEnd(int start)
        {
            var end = Cell.Text.IndexOf('\n', start);
            return end < 0 ? Cell.Text.Length : end;
        }
    }

    private sealed class CellParagraph(TextRunProperties text, int align) : TextParagraphProperties
    {
        public override FlowDirection FlowDirection => FlowDirection.LeftToRight;
        public override TextAlignment TextAlignment =>
            align switch { 1 => TextAlignment.Center, 2 => TextAlignment.Right, _ => TextAlignment.Left };
        public override double LineHeight => 0;
        public override bool FirstLineInParagraph => false;
        public override TextRunProperties DefaultTextRunProperties => text;
        public override TextWrapping TextWrapping => TextWrapping.Wrap;
        public override TextMarkerProperties? TextMarkerProperties => null;
        public override double Indent => 0;
    }
}
