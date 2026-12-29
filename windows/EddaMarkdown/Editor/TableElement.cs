using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using EddaMarkdown.Core;

namespace EddaMarkdown.Editor;

/// <summary>A table drawn as a grid in place of its source.</summary>
internal sealed class TableElement(
    int documentLength, MarkdownSpan table, IReadOnlyList<TableCell> cells, PreviewStyle style, Action<int> placeCaret)
    : DrawnElement(documentLength)
{
    /// <summary>The table laid out for the current width, once the line has been.</summary>
    public TableGrid? Grid { get; private set; }

    /// <summary>The source offset of the character under the mouse, or null when there is none.</summary>
    public int? CharacterAt(MouseEventArgs e) =>
        Grid!.SourceOffsets(MousePosition(e)).Character;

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
            placeCaret(Grid!.SourceOffsets(MousePosition(e)).Caret);
            e.Handled = true;
        }
    }
}
