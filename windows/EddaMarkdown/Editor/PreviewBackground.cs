using System.Windows;
using System.Windows.Media;
using EddaMarkdown.Core;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>Draws what lies behind the text: code backgrounds and quote bars.</summary>
internal sealed class PreviewBackground(LivePreview preview) : IBackgroundRenderer
{
    /// <summary>How far the background of code blocks reaches past the text on both sides.</summary>
    public const double CodeMargin = 10;

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawing)
    {
        var palette = preview.Style.Palette;
        var block = Rect.Empty;
        var inline = new BackgroundGeometryBuilder { CornerRadius = 3, AlignToWholePixels = true };

        foreach (var line in textView.VisualLines)
        {
            var area = new Rect(0, line.VisualTop - textView.VerticalOffset, textView.ActualWidth, line.Height);
            foreach (var quote in line.Elements.OfType<QuoteElement>())
            {
                quote.DrawBars(drawing, area, line.GetVisualPosition(quote.VisualColumn, VisualYPosition.LineTop).X, palette.Border);
            }
            if (line.FirstDocumentLine != line.LastDocumentLine)
            {
                continue;
            }
            foreach (var span in preview.Analysis.Touching(line.StartOffset, line.LastDocumentLine.EndOffset))
            {
                if (span.Kind == SpanKind.CodeBlock)
                {
                    // One rectangle for the whole block leaves no seams between its lines.
                    block.Union(Rect.Inflate(area, CodeMargin, 0));
                }
                else if (span.Kind == SpanKind.Code && span.Start >= line.StartOffset)
                {
                    inline.AddSegment(textView, new TextSegment { StartOffset = span.Start, EndOffset = span.End });
                }
            }
            if (!block.IsEmpty && block.Bottom < area.Bottom)
            {
                drawing.DrawRectangle(palette.CodeBackground, null, block);
                block = Rect.Empty;
            }
        }
        if (!block.IsEmpty)
        {
            drawing.DrawRectangle(palette.CodeBackground, null, block);
        }
        drawing.DrawGeometry(palette.CodeBackground, null, inline.CreateGeometry());
    }
}
