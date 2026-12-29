using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using EddaMarkdown.Core;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>A table drawn as a grid in place of its source.</summary>
internal sealed class TableElement(
    int documentLength, MarkdownSpan table, IReadOnlyList<TableCell> cells, VisualLine line, PreviewStyle style,
    Action<int> placeCaret)
    : DrawnElement(documentLength)
{
    private readonly int lineStart = line.StartOffset;

    /// <summary>The table laid out for the current width, once the line has been.</summary>
    public TableGrid? Grid { get; private set; }

    /// <summary>The source offset of the character under the mouse, or null when there is none.</summary>
    public int? CharacterAt(MouseEventArgs e) =>
        SourceOffsets(MousePosition(e)).Character;

    /// <summary>
    /// Like <see cref="TableGrid.SourceOffsets"/>, but in the current text. An edit further up moves the table without
    /// drawing it again.
    /// </summary>
    public (int? Character, int Caret) SourceOffsets(Point point)
    {
        var moved = line.StartOffset - lineStart;
        var (character, caret) = Grid!.SourceOffsets(point);
        return (character + moved, caret + moved);
    }

    protected override (Size Size, double Baseline) Measure(double availableWidth)
    {
        Grid = new TableGrid(cells, table.A, table.B, TextRunProperties, style, TextFormatter.Create(PreviewStyle.Formatting), availableWidth);
        return (Grid.Size, Grid.Size.Height);
    }

    protected override void Draw(DrawingContext drawing, Rect box) => Grid!.Draw(drawing, box.TopLeft);

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.None)
        {
            placeCaret(SourceOffsets(MousePosition(e)).Caret);
            e.Handled = true;
        }
    }
}
