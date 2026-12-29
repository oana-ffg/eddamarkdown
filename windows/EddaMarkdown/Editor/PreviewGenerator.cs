using EddaMarkdown.Core;
using EddaMarkdown.Files;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>Replaces the parts of a line that are not shown as source text.</summary>
internal sealed class PreviewGenerator(LivePreview preview, ImageStore images, Action<int> placeCaret) : VisualLineElementGenerator
{
    private readonly List<(int Start, Func<VisualLineElement> Create)> elements = [];

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        elements.Clear();
        if (!preview.IsCurrent())
        {
            return;
        }
        var line = context.VisualLine.FirstDocumentLine;
        var gridEnd = preview.GridEnd(line);
        var table = gridEnd is null
            ? default
            : preview.Analysis.Touching(line.Offset, line.EndOffset).First(span => span.Kind == SpanKind.Table);
        var textEnd = gridEnd is null ? line.EndOffset : table.Start;

        foreach (var part in LineParts.Find(preview.Analysis, line.Offset, textEnd, gridEnd is null && preview.IsRevealed(line)))
        {
            Add(part);
        }
        if (gridEnd is not null)
        {
            elements.Add((table.Start, () => CreateTable(table, gridEnd.EndOffset)));
        }
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        foreach (var (start, _) in elements)
        {
            if (start >= startOffset)
            {
                return start;
            }
        }
        return -1;
    }

    public override VisualLineElement ConstructElement(int offset) => elements.First(element => element.Start == offset).Create();

    private void Add(LinePart part)
    {
        var length = part.End - part.Start;
        var palette = preview.Style.Palette;
        Func<VisualLineElement>? create = part.Kind switch
        {
            PartKind.Hidden => () => new HiddenElement(length),
            PartKind.QuoteBars => () => new QuoteElement(length, part.Span.A),
            PartKind.Bullet => () => new BulletElement(length, palette.Muted),
            PartKind.Number => () => new ListMarkerText(CurrentContext.VisualLine, length),
            PartKind.Checkbox => () => CreateCheckbox(part.Span, length),
            PartKind.Rule => () => new RuleElement(length, palette.Border),
            _ => images.Find(preview.Analysis.Destination(part.Span)) is { } image
                ? () => new ImageElement(image, CurrentContext.TextView.ActualWidth, palette.Muted)
                : null,
        };
        if (create is not null)
        {
            elements.Add((part.Start, create));
        }
    }

    private TableElement CreateTable(MarkdownSpan table, int end)
    {
        var cells = preview.Analysis.Within(table.Start, table.End)
            .Where(span => span.Kind == SpanKind.TableCell)
            .Select(span => new TableCell(preview.Analysis, span, CurrentContext.Document))
            .ToList();
        return new TableElement(end - table.Start, table, cells, CurrentContext.VisualLine, preview.Style, placeCaret);
    }

    private CheckboxElement CreateCheckbox(MarkdownSpan task, int length)
    {
        var (document, line, isChecked) = (CurrentContext.Document, CurrentContext.VisualLine, task.A == 1);
        // An edit further up moves the line without drawing it again.
        var place = task.Start + 1 - line.StartOffset;
        return new CheckboxElement(
            length, isChecked, () => document.Replace(line.StartOffset + place, 1, isChecked ? " " : "x"), preview.Style.Palette);
    }
}
