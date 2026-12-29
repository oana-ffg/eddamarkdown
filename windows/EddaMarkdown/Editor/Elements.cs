using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using EddaMarkdown.Ui;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>Stands in for source text that is not shown as it is.</summary>
internal abstract class ReplacedElement(int documentLength, int visualLength = 1)
    : VisualLineElement(visualLength, documentLength)
{
    /// <summary>
    /// Stops on both sides in every mode. Otherwise deleting a word would also delete a table or address next to it.
    /// </summary>
    public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
    {
        var (start, end) = (VisualColumn, VisualColumn + VisualLength);
        return direction == LogicalDirection.Backward
            ? visualColumn > end ? end : visualColumn > start ? start : -1
            : visualColumn < start ? start : visualColumn < end ? end : -1;
    }
}

internal sealed class HiddenElement(int documentLength) : ReplacedElement(documentLength)
{
    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) => new TextHidden(1);
}

/// <summary>A list marker shown as text. Counting as whitespace makes wrapped lines align with the text after it.</summary>
internal sealed class ListMarkerText(VisualLine line, int length) : VisualLineText(line, length)
{
    public override bool IsWhitespace(int visualColumn) => true;

    protected override VisualLineText CreateInstance(int length) => new ListMarkerText(ParentVisualLine, length);
}

/// <summary>An element that draws itself in a box on the text line.</summary>
internal abstract class DrawnElement(int documentLength, int visualLength = 1)
    : ReplacedElement(documentLength, visualLength)
{
    private TextView? textView;

    /// <summary>Returns the size of the box and its distance from the top to the baseline.</summary>
    protected abstract (Size Size, double Baseline) Measure(double availableWidth);

    protected abstract void Draw(DrawingContext drawing, Rect box);

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
    {
        textView = context.TextView;
        return new Run(this);
    }

    /// <summary>The height and baseline of a line of text, so that the element does not change the line height.</summary>
    protected (double Height, double Baseline) TextLine()
    {
        var (family, size) = (TextRunProperties.Typeface.FontFamily, TextRunProperties.FontRenderingEmSize);
        return (family.LineSpacing * size, family.Baseline * size);
    }

    /// <summary>Where the mouse is, relative to the top left corner of the box.</summary>
    protected Point MousePosition(MouseEventArgs e)
    {
        var mouse = e.GetPosition(textView) + textView!.ScrollOffset;
        var line = textView.GetVisualLineFromVisualTop(mouse.Y);
        return (Point)(mouse - line.GetVisualPosition(VisualColumn, VisualYPosition.LineTop));
    }

    private sealed class Run(DrawnElement element) : TextEmbeddedObject
    {
        private Size size;
        private double baseline;

        public override LineBreakCondition BreakBefore => LineBreakCondition.BreakDesired;
        public override LineBreakCondition BreakAfter => LineBreakCondition.BreakDesired;
        public override bool HasFixedSize => true;
        public override CharacterBufferReference CharacterBufferReference => default;
        public override int Length => 1;
        public override TextRunProperties Properties => element.TextRunProperties;

        public override TextEmbeddedObjectMetrics Format(double remainingParagraphWidth)
        {
            (size, baseline) = element.Measure(remainingParagraphWidth);
            return new TextEmbeddedObjectMetrics(size.Width, size.Height, baseline);
        }

        public override Rect ComputeBoundingBox(bool rightToLeft, bool sideways) => new(new Point(0, -baseline), size);

        public override void Draw(DrawingContext drawingContext, Point origin, bool rightToLeft, bool sideways) =>
            element.Draw(drawingContext, new Rect(new Point(origin.X, origin.Y - baseline), size));
    }
}

/// <summary>The space for quote bars. The bars span wrapped lines, so <see cref="PreviewBackground"/> draws them.</summary>
internal sealed class QuoteElement(int documentLength, int depth) : DrawnElement(documentLength)
{
    private const double Step = 16;
    private const double BarWidth = 3;

    public override bool IsWhitespace(int visualColumn) => true;

    public void DrawBars(DrawingContext drawing, Rect line, double left, Brush brush)
    {
        for (var level = 0; level < depth; level++)
        {
            drawing.DrawRectangle(brush, null, new Rect(left + level * Step, line.Top, BarWidth, line.Height));
        }
    }

    protected override (Size Size, double Baseline) Measure(double availableWidth)
    {
        var (height, baseline) = TextLine();
        return (new Size(depth * Step, height), baseline);
    }

    protected override void Draw(DrawingContext drawing, Rect box)
    {
    }
}

internal sealed class BulletElement(int documentLength, Brush brush) : DrawnElement(documentLength)
{
    public override bool IsWhitespace(int visualColumn) => true;

    protected override (Size Size, double Baseline) Measure(double availableWidth)
    {
        var (height, baseline) = TextLine();
        return (new Size(TextRunProperties.FontRenderingEmSize * 0.6, height), baseline);
    }

    protected override void Draw(DrawingContext drawing, Rect box)
    {
        var radius = TextRunProperties.FontRenderingEmSize * 0.17;
        drawing.DrawEllipse(brush, null, new Point(box.X + box.Width / 2, box.Y + box.Height * 0.55), radius, radius);
    }
}

/// <summary>A task's checkbox. Clicking it changes the one character between the brackets.</summary>
internal sealed class CheckboxElement(int documentLength, bool isChecked, Action toggle, Palette palette)
    : DrawnElement(documentLength)
{
    public Action Toggle { get; } = toggle;

    public override bool IsWhitespace(int visualColumn) => true;

    protected override (Size Size, double Baseline) Measure(double availableWidth)
    {
        var (height, baseline) = TextLine();
        return (new Size(TextRunProperties.FontRenderingEmSize * 1.15, height), baseline);
    }

    protected override void Draw(DrawingContext drawing, Rect box)
    {
        var side = Math.Round(TextRunProperties.FontRenderingEmSize * 0.95);
        var square = new Rect(Math.Round(box.X) + 0.5, Math.Round(box.Y + (box.Height - side) / 2) + 0.5, side, side);
        if (!isChecked)
        {
            drawing.DrawRoundedRectangle(null, new Pen(palette.Muted, 1), square, 3, 3);
            return;
        }
        drawing.DrawRoundedRectangle(palette.Accent, null, square, 3, 3);
        var tick = new Pen(palette.Background, side / 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var corner = new Point(square.X + side * 0.42, square.Y + side * 0.7);
        drawing.DrawLine(tick, new Point(square.X + side * 0.24, square.Y + side * 0.52), corner);
        drawing.DrawLine(tick, corner, new Point(square.X + side * 0.76, square.Y + side * 0.3));
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            Toggle();
            e.Handled = true;
        }
    }

    protected override void OnQueryCursor(QueryCursorEventArgs e)
    {
        e.Cursor = Cursors.Hand;
        e.Handled = true;
    }
}

internal sealed class RuleElement(int documentLength, Brush brush) : DrawnElement(documentLength)
{
    protected override (Size Size, double Baseline) Measure(double availableWidth)
    {
        var (height, baseline) = TextLine();
        return (new Size(Math.Max(Math.Floor(availableWidth) - 1, 0), height), baseline);
    }

    protected override void Draw(DrawingContext drawing, Rect box) =>
        drawing.DrawRectangle(brush, null, new Rect(box.X, Math.Round(box.Y + box.Height / 2), box.Width, 1));
}
