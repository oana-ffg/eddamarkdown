using System.Windows;
using System.Windows.Media;
using EddaMarkdown.Core;
using EddaMarkdown.Ui;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>How each kind of Markdown looks. Styles add up, such as bold inside a heading.</summary>
internal sealed class PreviewStyle(Palette palette)
{
    private const double CodeScale = 0.9;

    /// <summary>Sharper than the default at the text sizes of a document.</summary>
    public const TextFormattingMode Formatting = TextFormattingMode.Display;

    private static readonly double[] HeadingScales = [1.7, 1.45, 1.25, 1.12, 1, 1];

    public static readonly FontFamily BodyFont = WithLineSpacing("Segoe UI");
    public static readonly FontFamily CodeFont = WithLineSpacing("Consolas");

    public Palette Palette { get; } = palette;

    public void Apply(VisualLineElementTextRunProperties text, MarkdownSpan span)
    {
        switch (span.Kind)
        {
            case SpanKind.Heading:
                Scale(text, HeadingScales[span.A - 1]);
                SetFont(text, weight: FontWeights.Bold);
                break;
            case SpanKind.Strong:
                SetFont(text, weight: FontWeights.Bold);
                break;
            case SpanKind.Emphasis:
                SetFont(text, style: FontStyles.Italic);
                break;
            case SpanKind.Strikethrough:
                text.SetTextDecorations(TextDecorations.Strikethrough);
                break;
            case SpanKind.Code:
            case SpanKind.CodeBlock:
            case SpanKind.Table:
                Scale(text, CodeScale);
                SetFont(text, CodeFont);
                break;
            case SpanKind.Frontmatter:
                Scale(text, CodeScale);
                SetFont(text, CodeFont);
                text.SetForegroundBrush(Palette.Muted);
                break;
            case SpanKind.Link:
            case SpanKind.Image:
                text.SetForegroundBrush(Palette.Accent);
                break;
            case SpanKind.Marker:
            case SpanKind.QuoteMarker:
            case SpanKind.ListMarker:
            case SpanKind.Task:
            case SpanKind.Rule:
                text.SetForegroundBrush(Palette.Muted);
                break;
        }
    }

    public static void SetFont(
        VisualLineElementTextRunProperties text,
        FontFamily? family = null,
        FontStyle? style = null,
        FontWeight? weight = null)
    {
        var old = text.Typeface;
        text.SetTypeface(new Typeface(family ?? old.FontFamily, style ?? old.Style, weight ?? old.Weight, old.Stretch));
    }

    /// <summary>The same font with a little more room between lines.</summary>
    private static FontFamily WithLineSpacing(string name)
    {
        const double extra = 0.15;
        var font = new FontFamily(name);
        var spaced = new FontFamily { LineSpacing = font.LineSpacing + extra, Baseline = font.Baseline + extra / 2 };
        spaced.FamilyMaps.Add(new FontFamilyMap { Target = name });
        return spaced;
    }

    private static void Scale(VisualLineElementTextRunProperties text, double factor)
    {
        text.SetFontRenderingEmSize(text.FontRenderingEmSize * factor);
        text.SetFontHintingEmSize(text.FontRenderingEmSize);
    }
}
