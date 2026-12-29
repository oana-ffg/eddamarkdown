namespace EddaMarkdown.Core;

/// <summary>What the core found in one version of a document, ready to look up by position.</summary>
internal sealed class Analysis
{
    public static readonly Analysis Empty = new([], "");

    private readonly MarkdownSpan[] spans;
    private readonly string strings;

    /// <summary>The furthest end among the spans up to each index, to find the ones that enclose a position.</summary>
    private readonly int[] reach;

    /// <param name="spans">The spans of the core, in any order. This object takes the array over.</param>
    /// <param name="strings">The link and image destinations.</param>
    public Analysis(MarkdownSpan[] spans, string strings)
    {
        // The core reports markers after the text they surround. The index keeps equal starts in the core's order.
        var order = new long[spans.Length];
        for (var i = 0; i < order.Length; i++)
        {
            order[i] = ((long)spans[i].Start << 32) | (uint)i;
        }
        Array.Sort(order, spans);

        reach = new int[spans.Length];
        var furthest = 0;
        for (var i = 0; i < spans.Length; i++)
        {
            reach[i] = furthest = Math.Max(furthest, spans[i].End);
        }
        this.spans = spans;
        this.strings = strings;
    }

    public IEnumerable<MarkdownSpan> OfKind(SpanKind kind) => spans.Where(span => span.Kind == kind);

    /// <summary>The spans that overlap or touch a range, ordered by start. Enclosing spans come first.</summary>
    public IEnumerable<MarkdownSpan> Touching(int start, int end)
    {
        var first = FirstFrom(start);
        while (first > 0 && reach[first - 1] >= start)
        {
            first--;
        }
        for (var i = first; i < spans.Length && spans[i].Start <= end; i++)
        {
            if (spans[i].End >= start)
            {
                yield return spans[i];
            }
        }
    }

    /// <summary>The spans that lie completely in a range, ordered by start.</summary>
    public IEnumerable<MarkdownSpan> Within(int start, int end)
    {
        for (var i = FirstFrom(start); i < spans.Length && spans[i].Start <= end; i++)
        {
            if (spans[i].End <= end)
            {
                yield return spans[i];
            }
        }
    }

    public string Destination(MarkdownSpan span) => strings.Substring(span.A, span.B);

    /// <summary>
    /// The range in this version whose spans differ from an earlier version, or null when none do.
    /// </summary>
    /// <param name="earlier">The analysis before an edit.</param>
    /// <param name="editStart">Where the edit starts. The text before it is the same in both versions.</param>
    /// <param name="editEnd">Where the edit ends in this version. The text after it is the same, but can have moved.</param>
    /// <param name="growth">How far that text moved.</param>
    public (int Start, int End)? ChangedSince(Analysis earlier, int editStart, int editEnd, int growth)
    {
        var shared = Math.Min(spans.Length, earlier.spans.Length);
        var head = 0;
        while (head < shared && spans[head].End <= editStart && IsSame(spans[head], earlier, earlier.spans[head], 0))
        {
            head++;
        }
        var tail = 0;
        while (tail < shared - head
            && spans[spans.Length - 1 - tail].Start >= editEnd
            && IsSame(spans[spans.Length - 1 - tail], earlier, earlier.spans[earlier.spans.Length - 1 - tail], growth))
        {
            tail++;
        }

        var (start, end) = (int.MaxValue, 0);
        for (var i = head; i < spans.Length - tail; i++)
        {
            start = Math.Min(start, spans[i].Start);
            end = Math.Max(end, spans[i].End);
        }
        for (var i = head; i < earlier.spans.Length - tail; i++)
        {
            // The edit can be on either side of the old position, so cover both.
            start = Math.Min(start, earlier.spans[i].Start + Math.Min(growth, 0));
            end = Math.Max(end, earlier.spans[i].End + Math.Max(growth, 0));
        }
        return start == int.MaxValue ? null : (Math.Max(start, 0), end);
    }

    private bool IsSame(MarkdownSpan span, Analysis other, MarkdownSpan old, int shift)
    {
        if (span.Start != old.Start + shift || span.End != old.End + shift || span.Kind != old.Kind
            || span.B != old.B || span.Align != old.Align)
        {
            return false;
        }
        return span.Kind is SpanKind.Link or SpanKind.Image
            ? string.CompareOrdinal(strings, span.A, other.strings, old.A, span.B) == 0
            : span.A == old.A;
    }

    private int FirstFrom(int start)
    {
        var (low, high) = (0, spans.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (spans[middle].Start < start)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }
}
