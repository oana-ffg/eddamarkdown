using EddaMarkdown.Core;

namespace EddaMarkdown.Editor;

internal enum PartKind
{
    Hidden,
    QuoteBars,
    Bullet,

    /// <summary>A list number. It stays text, and wrapped lines align with the text after it.</summary>
    Number,

    Checkbox,
    Rule,

    /// <summary>The first picture that a line mentions, drawn below it. It takes no source text.</summary>
    Image,
}

/// <summary>A piece of a line that is not drawn as its source text.</summary>
internal readonly struct LinePart(PartKind kind, int start, int end, MarkdownSpan span)
{
    public PartKind Kind { get; } = kind;
    public int Start { get; } = start;
    public int End { get; } = end;
    public MarkdownSpan Span { get; } = span;
}

internal static class LineParts
{
    /// <summary>Finds the parts of a line in order, without overlaps.</summary>
    /// <param name="analysis">The spans of the document.</param>
    /// <param name="lineStart">Where the line starts.</param>
    /// <param name="lineEnd">Where the line ends, before its line break.</param>
    /// <param name="isRevealed">Whether the caret or selection touches the line, so it shows its source.</param>
    public static List<LinePart> Find(Analysis analysis, int lineStart, int lineEnd, bool isRevealed)
    {
        var parts = new List<LinePart>();
        LinePart? image = null;
        var at = lineStart;

        foreach (var span in analysis.Touching(lineStart, lineEnd))
        {
            if (span.Kind == SpanKind.Image && span.End <= lineEnd)
            {
                image ??= new LinePart(PartKind.Image, lineEnd, lineEnd, span);
            }
            if (KindOf(span, isRevealed) is not { } kind)
            {
                continue;
            }
            var start = Math.Max(span.Start, at);
            var end = Math.Min(span.End, lineEnd);
            if (kind == PartKind.Checkbox && parts.Count > 0 && parts[parts.Count - 1].Kind == PartKind.Bullet)
            {
                // A checkbox takes the place of its bullet.
                start = parts[parts.Count - 1].Start;
                parts.RemoveAt(parts.Count - 1);
            }
            if (start < end)
            {
                parts.Add(new LinePart(kind, start, end, span));
                at = end;
            }
        }
        if (image is not null)
        {
            parts.Add(image.Value);
        }
        return parts;
    }

    private static PartKind? KindOf(MarkdownSpan span, bool isRevealed) => span.Kind switch
    {
        SpanKind.ListMarker when span.A == 1 || isRevealed => PartKind.Number,
        _ when isRevealed => null,
        SpanKind.Marker => PartKind.Hidden,
        SpanKind.QuoteMarker => PartKind.QuoteBars,
        SpanKind.ListMarker => PartKind.Bullet,
        SpanKind.Task => PartKind.Checkbox,
        SpanKind.Rule => PartKind.Rule,
        _ => null,
    };
}
