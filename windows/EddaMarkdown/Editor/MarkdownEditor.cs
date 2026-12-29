using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using EddaMarkdown.Core;
using EddaMarkdown.Files;
using EddaMarkdown.Ui;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Search;

namespace EddaMarkdown.Editor;

/// <summary>The live-preview editor. Its text is always the exact Markdown source.</summary>
internal sealed class MarkdownEditor : TextEditor
{
    /// <summary>Lines stay readable in wide windows.</summary>
    private const double LargestTextWidth = 820;

    private const double SmallestMargin = 24;

    /// <summary>Marks the undo steps that consist of typed text.</summary>
    private static readonly object Typing = new();

    private static readonly RoutedCommand InsertLink = new(nameof(InsertLink), typeof(MarkdownEditor));

    private readonly LivePreview preview;
    private readonly ImageStore images;
    private readonly SearchPanel search;
    private int typedUntil;

    public MarkdownEditor()
    {
        var textView = TextArea.TextView;
        preview = new LivePreview(TextArea);
        images = new ImageStore(textView);
        textView.ElementGenerators.Add(new PreviewGenerator(preview, images, PlaceCaret));
        textView.LineTransformers.Add(new PreviewColorizer(preview));
        textView.BackgroundRenderers.Add(new PreviewBackground(preview));

        // The background of code reaches into this margin, which is still inside the scrolled area.
        textView.ClipToBounds = false;
        textView.Margin = new Thickness(PreviewBackground.CodeMargin, 0, PreviewBackground.CodeMargin, 0);
        BorderThickness = default;

        FontFamily = PreviewStyle.BodyFont;
        TextOptions.SetTextFormattingMode(this, PreviewStyle.Formatting);
        WordWrap = true;
        // These would change how the source looks or copies, or need the text to be on a grid.
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.EnableRectangularSelection = false;
        Options.EnableTextDragDrop = false;
        Options.CutCopyWholeLine = false;
        TextArea.SelectionBorder = null;
        TextArea.SelectionForeground = null;
        TextArea.SelectionCornerRadius = 2;

        Bind(ApplicationCommands.Copy, Copy);
        Bind(ApplicationCommands.Cut, Cut);
        Bind(ApplicationCommands.Paste, Paste);
        Bind(EditingCommands.TabForward, () => Perform(Indent(outward: false) ?? Replace("\t")));
        Bind(EditingCommands.TabBackward, () => Perform(Indent(outward: true)));
        Bind(EditingCommands.ToggleBold, () => Toggle("**"), Key.B);
        Bind(EditingCommands.ToggleItalic, () => Toggle("*"), Key.I);
        Bind(InsertLink, () => Perform(Edits.Link(Document, SelectionStart, SelectionLength)), Key.K);
        TextArea.TextEntering += OnTextEntering;
        textView.PreviewMouseLeftButtonDown += OnMouseDown;
        textView.QueryCursor += OnQueryCursor;
        textView.SizeChanged += OnTextWidthChanged;
        search = SearchPanel.Install(this);
    }

    /// <summary>The user followed a link to this destination.</summary>
    public event Action<string>? LinkFollowed;

    public Analysis Analysis => preview.Analysis;

    /// <summary>The document's own path, for its images. It changes when the file is renamed.</summary>
    public string DocumentPath
    {
        set => images.DocumentPath = value;
    }

    public IReadOnlyList<string> ProjectFolders
    {
        set => images.ProjectFolders = value;
    }

    /// <summary>Shows a document that was not on screen before.</summary>
    public void Show(OpenDocument document)
    {
        DocumentPath = document.Location;
        preview.Attach(document.Text);
        Document = document.Text;
        preview.Reveal();
        ScrollToHome();
    }

    public void SetPalette(Palette palette)
    {
        Background = palette.Background;
        Foreground = palette.Text;
        TextArea.Caret.CaretBrush = palette.Text;
        TextArea.SelectionBrush = palette.Selection;
        search.MarkerBrush = palette.Match;
        preview.SetPalette(palette);
    }

    /// <summary>The destination of the link that a character belongs to.</summary>
    public string? LinkAt(int? character)
    {
        if (character is not { } offset)
        {
            return null;
        }
        var links = Analysis.Touching(offset, offset + 1)
            .Where(span => span.Kind == SpanKind.Link && span.Start <= offset && offset < span.End)
            .ToList();
        return links.Count == 0 ? null : Analysis.Destination(links[links.Count - 1]);
    }

    /// <summary>Makes the search commands work while another control has the focus.</summary>
    public void RegisterSearch(CommandBindingCollection bindings) => search.RegisterCommands(bindings);

    /// <summary>Applies an edit as one undo step.</summary>
    public void Perform(Edit? edit)
    {
        if (edit is null)
        {
            return;
        }
        // The update starts first, so that undo also brings the selection back.
        using (Document.RunUpdate())
        {
            TextArea.ClearSelection();
            Document.Replace(edit.Start, edit.Length, edit.Text);
        }
        CaretOffset = edit.SelectionStart + edit.SelectionLength;
        if (edit.SelectionLength > 0)
        {
            TextArea.Selection = Selection.Create(TextArea, edit.SelectionStart, edit.SelectionStart + edit.SelectionLength);
        }
        TextArea.Caret.BringCaretToView();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var margin = Math.Max(SmallestMargin, Math.Floor((ActualWidth - LargestTextWidth) / 2));
        margin -= PreviewBackground.CodeMargin;
        Padding = new Thickness(margin, SmallestMargin / 2, margin, 0);
    }

    /// <summary>Gives a command its own action, in place of the one that the text area has for it.</summary>
    private void Bind(RoutedCommand command, Action action, Key? controlKey = null)
    {
        var bindings = TextArea.DefaultInputHandler.Editing.CommandBindings;
        foreach (var old in bindings.Where(binding => binding.Command == command).ToList())
        {
            bindings.Remove(old);
        }
        bindings.Add(new CommandBinding(command, (_, _) => action(), (_, e) => e.CanExecute = true));
        if (controlKey is { } key)
        {
            TextArea.InputBindings.Add(new KeyBinding(command, key, ModifierKeys.Control));
        }
    }

    private Edit Replace(string text) => Edits.Insert(text, SelectionStart, SelectionLength);

    private Edit? Indent(bool outward) => Edits.Indent(Document, SelectionStart, SelectionLength, outward);

    private void Toggle(string mark) => Perform(Edits.Toggle(mark, Document, SelectionStart, SelectionLength));

    private new void Copy()
    {
        if (SelectionLength > 0)
        {
            Clipboard.SetText(TextUtilities.NormalizeNewLines(SelectedText, "\r\n"));
        }
    }

    private new void Cut()
    {
        Copy();
        Perform(Replace(""));
    }

    private new void Paste()
    {
        if (Clipboard.ContainsText())
        {
            Perform(Replace(Edits.Adapt(Clipboard.GetText(), Document)));
        }
    }

    private void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (e.Text is "\n" or "\r" or "\r\n")
        {
            Perform((IsInCode(SelectionStart) ? null : Edits.NewLine(Document, SelectionStart, SelectionLength))
                ?? Replace(Edits.LineBreak(Document)));
        }
        else
        {
            TypeText(Edits.Adapt(e.Text, Document));
        }
        e.Handled = true;
    }

    /// <summary>Joins typed text into one undo step per word.</summary>
    private void TypeText(string text)
    {
        var undo = Document.UndoStack;
        if (undo.LastGroupDescriptor == Typing && SelectionLength == 0 && CaretOffset == typedUntil && !string.IsNullOrWhiteSpace(text))
        {
            undo.StartContinuedUndoGroup(Typing);
        }
        else
        {
            undo.StartUndoGroup(Typing);
        }
        try
        {
            Perform(Replace(text));
        }
        finally
        {
            undo.EndUndoGroup();
        }
        typedUntil = CaretOffset;
    }

    private bool IsInCode(int offset) => Analysis.Touching(offset, offset).Any(span =>
        span.Kind is SpanKind.CodeBlock or SpanKind.Frontmatter && span.Start < offset);

    /// <summary>Puts the caret in a table cell. The mouse button is still down, so reveal the source here.</summary>
    private void PlaceCaret(int offset)
    {
        TextArea.Focus();
        TextArea.ClearSelection();
        CaretOffset = offset;
        preview.Reveal();
        TextArea.Caret.BringCaretToView();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && LinkAt(e) is { } destination)
        {
            e.Handled = true;
            LinkFollowed?.Invoke(destination);
        }
    }

    private void OnQueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && LinkAt(e) is not null)
        {
            e.Cursor = Cursors.Hand;
            e.Handled = true;
        }
    }

    private string? LinkAt(MouseEventArgs e) => LinkAt(CharacterAt(e));

    /// <summary>The source offset of the character under the mouse, or null when there is none.</summary>
    private int? CharacterAt(MouseEventArgs e)
    {
        var textView = TextArea.TextView;
        var mouse = e.GetPosition(textView) + textView.ScrollOffset;
        var line = textView.GetVisualLineFromVisualTop(mouse.Y);
        if (line is null || mouse.X >= line.GetTextLineByVisualYPosition(mouse.Y).Width)
        {
            return null;
        }
        var column = line.GetVisualColumnFloor(mouse);
        return line.Elements.First(element => column < element.VisualColumn + element.VisualLength) is TableElement table
            ? table.CharacterAt(e)
            : line.StartOffset + line.GetRelativeOffset(column);
    }

    /// <summary>Lines are laid out again before the new width is known, which leaves pictures at the old one.</summary>
    private void OnTextWidthChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && Analysis.OfKind(SpanKind.Image).Any())
        {
            TextArea.TextView.Redraw();
        }
    }
}
