using EddaMarkdown.Core;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>Styles the text of each line. Tables that are drawn as a grid style themselves.</summary>
internal sealed class PreviewColorizer(LivePreview preview) : DocumentColorizingTransformer
{
    protected override void ColorizeLine(DocumentLine line)
    {
        var visualLine = CurrentContext.VisualLine;
        if (visualLine.FirstDocumentLine != visualLine.LastDocumentLine)
        {
            return;
        }

        // Spaces are too narrow in the body font to show how deep a list is nested.
        var indentation = TextUtilities.GetLeadingWhitespace(CurrentContext.Document, line);
        ChangeLinePart(indentation.Offset, indentation.EndOffset, element =>
            PreviewStyle.SetFont(element.TextRunProperties, PreviewStyle.CodeFont));

        foreach (var span in preview.Analysis.Touching(line.Offset, line.EndOffset))
        {
            var start = Math.Max(span.Start, line.Offset);
            var end = Math.Min(span.End, line.EndOffset);
            if (start < end)
            {
                ChangeLinePart(start, end, element => preview.Style.Apply(element.TextRunProperties, span));
            }
        }
    }
}
