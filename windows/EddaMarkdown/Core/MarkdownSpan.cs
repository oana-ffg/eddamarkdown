using System.Runtime.InteropServices;

namespace EddaMarkdown.Core;

/// <summary>The kinds in <c>core/include/edda.h</c>, which documents their values.</summary>
internal enum SpanKind : uint
{
    Marker = 0,
    Heading = 1,
    Strong = 2,
    Emphasis = 3,
    Strikethrough = 4,
    Code = 5,
    CodeBlock = 6,
    QuoteMarker = 7,
    Link = 8,
    Image = 9,
    ListMarker = 10,
    Task = 11,
    Rule = 12,
    Frontmatter = 13,
    Table = 14,
    TableCell = 15,
    LineBreak = 16,
}

/// <summary><c>EddaSpan</c> in the C interface.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct MarkdownSpan
{
    private readonly uint start;
    private readonly uint end;
    private readonly SpanKind kind;
    private readonly uint a;
    private readonly uint b;
    private readonly uint align;

    public int Start => (int)start;
    public int End => (int)end;
    public SpanKind Kind => kind;
    public int A => (int)a;
    public int B => (int)b;
    public int Align => (int)align;
}
