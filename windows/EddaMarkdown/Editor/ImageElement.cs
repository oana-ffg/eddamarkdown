using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>
/// A picture below the text of its line. It claims the full width, so it always wraps to a row of its
/// own. A hidden column in front of it keeps the caret at the end of the line on the text's row.
/// </summary>
internal sealed class ImageElement(LocalImage image, double fullWidth, Brush errorBrush)
    : DrawnElement(documentLength: 0, visualLength: 2)
{
    private const double Margin = 6;

    /// <summary>Together with the lack of caret stops, this keeps the caret out of the picture's row.</summary>
    public override bool HandlesLineBorders => true;

    public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode) => -1;

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
        startVisualColumn == VisualColumn ? new TextHidden(1) : base.CreateTextRun(startVisualColumn, context);

    protected override (Size Size, double Baseline) Measure(double availableWidth)
    {
        var height = (image.Picture.IsFaulted ? TextLine().Height : PictureSize.Height) + 2 * Margin;
        return (new Size(fullWidth, height), height);
    }

    protected override void Draw(DrawingContext drawing, Rect box)
    {
        var corner = new Point(box.X, box.Y + Margin);
        if (image.Picture.Status == TaskStatus.RanToCompletion)
        {
            drawing.DrawImage(image.Picture.Result, new Rect(corner, PictureSize));
        }
        else if (image.Picture.IsFaulted)
        {
            drawing.DrawText(Message($"This picture cannot be shown. {image.Picture.Exception.InnerException.Message}"), corner);
        }
    }

    private Size PictureSize
    {
        get
        {
            var scale = Math.Min(1, fullWidth / image.Size.Width);
            return new Size(image.Size.Width * scale, image.Size.Height * scale);
        }
    }

    private FormattedText Message(string text) => new(
        text,
        TextRunProperties.CultureInfo,
        FlowDirection.LeftToRight,
        TextRunProperties.Typeface,
        TextRunProperties.FontRenderingEmSize,
        errorBrush,
        pixelsPerDip: 1)
    {
        MaxTextWidth = fullWidth,
        MaxLineCount = 1,
        Trimming = TextTrimming.CharacterEllipsis,
    };
}
