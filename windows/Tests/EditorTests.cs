using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EddaMarkdown.Editor;
using EddaMarkdown.Files;
using EddaMarkdown.Ui;
using ICSharpCode.AvalonEdit;

namespace EddaMarkdown.Tests;

[TestClass]
public class EditorTests
{
    /// <summary>High enough to have every line of the sample on screen, also after many edits.</summary>
    private const double Tall = 20_000;

    [TestMethod]
    public void LookingAtADocumentNeverChangesIt() => WithEditor(Sample.Text.Replace("\n", "\r\n") + "trailing  \r\n\n\t", (editor, document) =>
    {
        var text = editor.Text;
        for (var offset = 0; offset <= text.Length; offset += 7)
        {
            editor.CaretOffset = offset;
            editor.UpdateLayout();
        }
        editor.SelectAll();
        editor.UpdateLayout();
        Assert.AreEqual(text, editor.Text);
        Assert.IsFalse(editor.Document.UndoStack.CanUndo);
        Assert.IsTrue(document.IsSaved);
    });

    /// <summary>Redrawing only what changed has to give the same result as drawing everything.</summary>
    [TestMethod]
    public void AnEditedDocumentLooksLikeAFreshOne()
    {
        var seed = Environment.TickCount;
        var random = new Random(seed);
        string[] pieces = ["*", "**", "`", "```\n", "\n", "\n\n", "|", "> ", "- ", "- [ ] ", "# ", "x", " ", "---\n", "[a](b)", "🐈", "\r\n", "<br>", "|a|b|\n|-|-|\n|c|d|\n"];
        WithEditor(Sample.Text, (editor, _) =>
        {
            for (var step = 0; step < 400; step++)
            {
                var length = editor.Document.TextLength;
                var start = random.Next(length + 1);
                var removed = step % 3 == 0 ? Math.Min(length - start, random.Next(7)) : 0;
                if (IsInsideCharacter(editor, start) || IsInsideCharacter(editor, start + removed))
                {
                    continue;
                }
                editor.Select(start, removed);
                editor.Perform(Edits.Insert(pieces[random.Next(pieces.Length)], start, removed));
                editor.UpdateLayout();
                if (step % 8 == 0)
                {
                    WithEditor(editor.Text, (fresh, _) =>
                    {
                        fresh.CaretOffset = editor.CaretOffset;
                        fresh.UpdateLayout();
                        var (expected, actual) = (Describe(fresh), Describe(editor));
                        for (var i = 0; i < Math.Max(expected.Count, actual.Count); i++)
                        {
                            Assert.AreEqual(expected.ElementAtOrDefault(i), actual.ElementAtOrDefault(i), $"Seed {seed}, step {step}");
                        }
                    });
                }
            }
        });
    }

    [TestMethod]
    public void SyntaxShowsOnlyOnTheCaretLine() => WithEditor("**one**\n\n**two**\n", (editor, _) =>
    {
        editor.CaretOffset = 2;
        Assert.AreEqual((false, true), (HasHiddenText(editor, 1), HasHiddenText(editor, 3)));
        editor.CaretOffset = 12;
        Assert.AreEqual((true, false), (HasHiddenText(editor, 1), HasHiddenText(editor, 3)));
        editor.Select(0, 12);
        Assert.AreEqual((false, false), (HasHiddenText(editor, 1), HasHiddenText(editor, 3)));
    });

    [TestMethod]
    [DataRow("a\n\n|x|y|\n|-|-|\n|1|2|", true, DisplayName = "at the end of the file")]
    [DataRow("a\r\n\r\n|x|y|\r\n|-|-|\r\n|1|2|\r\n\r\nb", true, DisplayName = "with CRLF")]
    [DataRow("a\n\n|x|y|\n|-|-|\n|1|\n|2|3|\n\nb", true, DisplayName = "with a short row")]
    [DataRow("a\n\n> |x|y|\n> |-|-|\n> |1|2|\n\nb", true, DisplayName = "in a quote")]
    [DataRow("a\n\n- |x|y|\n  |-|-|\n  |1|2|\n\nb", false, DisplayName = "beside a list marker")]
    public void TablesAreDrawnWhenEveryLineIsARow(string text, bool isDrawn) => WithEditor(text, (editor, _) =>
    {
        Assert.AreEqual(isDrawn, Tables(editor).Any());
        if (isDrawn)
        {
            editor.CaretOffset = editor.Text.IndexOf('1');
            Assert.IsEmpty(Tables(editor));
            editor.CaretOffset = 0;
            Assert.HasCount(1, Tables(editor));
        }
    });

    [TestMethod]
    public void EveryPlaceInAGridLeadsToItsOwnRow() => WithEditor("a\n\n|x|y|\n|-|-|\n|1|\n|[link](b.md)|3|\n\nb", (editor, _) =>
    {
        var grid = Tables(editor).Single().Grid!;
        var rowHeight = grid.Size.Height / 3;
        for (var row = 0; row < 3; row++)
        {
            foreach (var x in new[] { -5.0, 12, grid.Size.Width - 12, 900 })
            {
                var caret = grid.SourceOffsets(new Point(x, (row + 0.5) * rowHeight)).Caret;
                Assert.AreEqual(row == 0 ? 3 : row + 4, editor.Document.GetLineByOffset(caret).LineNumber, $"Row {row}, at {x}");
            }
        }
        var onLink = grid.SourceOffsets(new Point(14, 2.5 * rowHeight)).Character;
        Assert.AreEqual("b.md", editor.LinkAt(onLink));
        // Right of the text in the short cell above the link.
        Assert.IsNull(grid.SourceOffsets(new Point(30, 1.5 * rowHeight)).Character);
        Assert.IsNull(grid.SourceOffsets(new Point(900, 2.5 * rowHeight)).Character);
    });

    [TestMethod]
    public void TogglingACheckboxIsOneUndoableCharacter() => WithEditor("- [ ] a\n- [x] b\n\nend", (editor, _) =>
    {
        editor.CaretOffset = editor.Text.Length;
        editor.UpdateLayout();
        var box = editor.TextArea.TextView.VisualLines[0].Elements.OfType<CheckboxElement>().Single();
        box.Toggle();
        Assert.AreEqual("- [x] a\n- [x] b\n\nend", editor.Text);
        editor.Undo();
        Assert.AreEqual("- [ ] a\n- [x] b\n\nend", editor.Text);
    });

    [TestMethod]
    [DataRow("one\r\ntwo", "one\r\n\r\ntwo")]
    [DataRow("one\rtwo", "one\r\rtwo")]
    [DataRow("- one\r\ntwo", "- one\r\n- \r\ntwo")]
    [DataRow("```\r\n- one\r\n```", "```\r\n- one\r\n\r\n```")]
    public void EnterUsesTheLineEndingOfTheDocument(string before, string after) => WithEditor(before, (editor, _) =>
    {
        editor.CaretOffset = before.IndexOf("one", StringComparison.Ordinal) + 3;
        Type(editor, "\n");
        Assert.AreEqual(after, editor.Text);
    });

    [TestMethod]
    public void TypingIsUndoneWordByWord() => WithEditor("", (editor, _) =>
    {
        foreach (var letter in "two words")
        {
            Type(editor, letter.ToString());
        }
        editor.Undo();
        Assert.AreEqual("two", editor.Text);
        editor.Undo();
        Assert.AreEqual("", editor.Text);
    });

    [TestMethod]
    public void TabIndentsItemsAndOtherwiseInsertsATab() => WithEditor("- a\nb", (editor, _) =>
    {
        editor.CaretOffset = 3;
        EditingCommands.TabForward.Execute(null, editor.TextArea);
        Assert.AreEqual("  - a\nb", editor.Text);
        EditingCommands.TabBackward.Execute(null, editor.TextArea);
        Assert.AreEqual("- a\nb", editor.Text);
        editor.CaretOffset = 5;
        EditingCommands.TabForward.Execute(null, editor.TextArea);
        Assert.AreEqual("- a\nb\t", editor.Text);
    });

    [TestMethod]
    public void ShortcutsBelongToMarkdown() => WithEditor("word", (editor, _) =>
    {
        // The last binding of a key is the one that counts, and the text editor has its own for some of them.
        foreach (var (key, expected) in new[] { (Key.B, "**word**"), (Key.I, "*word*"), (Key.K, "[word]()") })
        {
            editor.Select(0, 4);
            var binding = editor.TextArea.InputBindings.OfType<KeyBinding>()
                .Last(each => each.Key == key && each.Modifiers == ModifierKeys.Control);
            ((RoutedCommand)binding.Command).Execute(null, editor.TextArea);
            Assert.AreEqual(expected, editor.Text);
            editor.Undo();
        }
    });

    [TestMethod]
    public void DeletingAWordNextToATableKeepsTheTable() => WithEditor("|x|y|\n|-|-|\n|1|2|\n\nend", (editor, _) =>
    {
        editor.CaretOffset = editor.Document.GetLineByNumber(4).Offset;
        editor.UpdateLayout();
        EditingCommands.DeletePreviousWord.Execute(null, editor.TextArea);
        StringAssert.StartsWith(editor.Text, "|x|y|\n|-|-|\n|1|2|");
    });

    [TestMethod]
    public void ACellFollowsALinkThatIsDefinedElsewhere() =>
        WithEditor("|x|\n|-|\n|[link][ref]|\n\n[ref]: old.md\n\nend", (editor, _) =>
        {
            editor.CaretOffset = editor.Text.Length;
            Assert.AreEqual("old.md", LinkInTable());
            editor.Document.Replace(editor.Text.IndexOf("old", StringComparison.Ordinal), 3, "new");
            Assert.AreEqual("new.md", LinkInTable());

            string? LinkInTable()
            {
                var grid = Tables(editor).Single().Grid!;
                return editor.LinkAt(grid.SourceOffsets(new Point(14, grid.Size.Height * 0.75)).Character);
            }
        });

    /// <summary>The preview must not move the caret or change what undo does.</summary>
    [TestMethod]
    public void TheCaretMovesLikeInAPlainEditor()
    {
        const string text = "Some **bold and *nested* text** with `code` and [a link](b.md) in it.\n\n- [ ] a *task* here\n";
        var seed = Environment.TickCount;
        var random = new Random(seed);
        WithEditor(text, (editor, _) =>
        {
            var plain = new TextEditor { Text = text, Width = 860, Height = 600, WordWrap = true };
            ((Panel)editor.Parent).Children.Add(plain);
            for (var step = 0; step < 300; step++)
            {
                var action = random.Next(6);
                if (step % 5 == 0)
                {
                    var offset = random.Next(editor.Document.TextLength + 1);
                    var length = random.Next(3) == 0 ? Math.Min(4, editor.Document.TextLength - offset) : 0;
                    foreach (var each in new[] { editor, plain })
                    {
                        each.Select(offset, length);
                        each.CaretOffset = offset + length;
                        each.Select(offset, length);
                    }
                }
                foreach (var each in new[] { editor, plain })
                {
                    each.UpdateLayout();
                    switch (action)
                    {
                        case 0 or 1:
                            each.TextArea.PerformTextInput("x");
                            break;
                        case 2:
                            each.TextArea.PerformTextInput(" ");
                            break;
                        case 3:
                            EditingCommands.Backspace.Execute(null, each.TextArea);
                            break;
                        case 4:
                            EditingCommands.Delete.Execute(null, each.TextArea);
                            break;
                        default:
                            EditingCommands.MoveRightByCharacter.Execute(null, each.TextArea);
                            break;
                    }
                }
                Assert.AreEqual((plain.Text, plain.CaretOffset), (editor.Text, editor.CaretOffset), $"Seed {seed}, step {step}, action {action}");
            }
            while (editor.CanUndo)
            {
                editor.Undo();
            }
            Assert.AreEqual(text, editor.Text);
        });
    }

    [TestMethod]
    public void UndoBringsTheCaretAndSelectionBack() => WithEditor("a **bold** word", (editor, _) =>
    {
        editor.CaretOffset = 6;
        Type(editor, "x");
        Assert.AreEqual(7, editor.CaretOffset);
        editor.Undo();
        Assert.AreEqual(6, editor.CaretOffset);

        editor.Select(4, 4);
        Type(editor, "y");
        Assert.AreEqual("a **y** word", editor.Text);
        editor.Undo();
        Assert.AreEqual("bold", editor.SelectedText);
    });

    [TestMethod]
    public void PicturesLoadOnlyFromTheFoldersOfTheUser()
    {
        using var outside = new TemporaryFolder();
        WritePicture(Path.Combine(outside.Location, "p.png"));
        var text = $"![a](p.png)\n\n![b](<{outside.Location}\\p.png>)\n\n![c](https://a.dev/p.png)\n\nend";
        WithEditor(text, (editor, document) =>
        {
            var folder = Path.GetDirectoryName(document.Location)!;
            WritePicture(Path.Combine(folder, "p.png"));
            editor.CaretOffset = text.Length;
            var images = new ImageStore(editor.TextArea.TextView) { DocumentPath = document.Location };
            Assert.IsTrue(images.Find("later.png")!.Picture.IsFaulted);
            WritePicture(Path.Combine(folder, "later.png"));
            Assert.AreEqual(100, images.Find("later.png")!.Size.Width);
            Assert.AreEqual(100, images.Find("p.png")!.Size.Width);
            Assert.IsTrue(images.Find(Path.Combine(outside.Location, "p.png"))!.Picture.IsFaulted);
            Assert.IsNull(images.Find("https://a.dev/p.png"));
            images.ProjectFolders = [outside.Location];
            Assert.AreEqual(100, images.Find(Path.Combine(outside.Location, "p.png"))!.Size.Width);
        });
    }

    [TestMethod]
    public void TypingInALargeDocumentIsFast() => WithEditor(Sample.Large, (editor, _) =>
    {
        Assert.IsGreaterThan(300_000, editor.Text.Length);
        editor.CaretOffset = editor.Text.IndexOf("The end", 150_000, StringComparison.Ordinal);
        editor.TextArea.Caret.BringCaretToView();
        editor.UpdateLayout();
        var (work, total) = (new List<double>(), new List<double>());
        for (var i = 0; i < 60; i++)
        {
            var clock = Stopwatch.StartNew();
            Type(editor, "a");
            editor.UpdateLayout();
            work.Add(clock.Elapsed.TotalMilliseconds);
            UserInterface.Settle();
            total.Add(clock.Elapsed.TotalMilliseconds);
        }
        work.Sort();
        total.Sort();
        Console.WriteLine($"Typing: {work[30]:0.0} ms, {work[57]:0.0} ms for the slowest twentieth, {work[59]:0.0} ms at worst");
        Console.WriteLine($"Until idle, with waiting for the screen: {total[30]:0.0} ms");
        Assert.IsLessThan(16.0, work[30]);
    }, height: 900);

    /// <summary>Set EDDA_SNAPSHOTS to a folder to write pictures of the editor there.</summary>
    [TestMethod]
    public void Snapshots()
    {
        if (Environment.GetEnvironmentVariable("EDDA_SNAPSHOTS") is not { } folder)
        {
            return;
        }
        foreach (var (name, palette) in new[] { ("light", Palette.Light), ("dark", Palette.Dark) })
        {
            foreach (var (state, caret) in new[] { ("reading", "The end"), ("table", "On a diet"), ("selection", "Weighed") })
            {
                var text = Sample.Text.Replace("The end.", "![A test picture](p.png)\n\nThe end.");
                WithEditor(text, (editor, document) =>
                {
                    WritePicture(Path.Combine(Path.GetDirectoryName(document.Location)!, "p.png"));
                    editor.TextArea.TextView.Redraw();
                    editor.SetPalette(palette);
                    editor.CaretOffset = text.IndexOf(caret, StringComparison.Ordinal);
                    if (state == "selection")
                    {
                        editor.Select(editor.CaretOffset, 40);
                    }
                    editor.UpdateLayout();
                    UserInterface.Settle();
                    Thread.Sleep(300);
                    UserInterface.Settle();
                    Save(editor, Path.Combine(folder, $"editor-{state}-{name}.png"));
                }, height: 1250);
            }
        }
    }

    internal static void Save(FrameworkElement element, string path)
    {
        const double scale = 1.5;
        var picture = new RenderTargetBitmap(
            (int)(element.ActualWidth * scale), (int)(element.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(element);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Lines that an edit further up only moves are not drawn again.</summary>
    [TestMethod]
    [DataRow(0, "abcd")]
    [DataRow(3, "")]
    public void CheckboxesAndTablesFollowEditsFurtherUp(int removed, string inserted) => WithEditor(
        "start\n\n- [ ] task\n\n|a|b|\n|-|-|\n|[link](a.md)|x|\n", (editor, _) =>
    {
        editor.Document.Replace(0, removed, inserted);
        editor.UpdateLayout();
        var table = Tables(editor).Single();
        var (character, caret) = table.SourceOffsets(new Point(14, 0.75 * table.Grid!.Size.Height));
        Assert.AreEqual("a.md", editor.LinkAt(character));
        Assert.AreEqual(7, editor.Document.GetLineByOffset(caret).LineNumber);

        var expected = editor.Text.Replace("[ ]", "[x]");
        editor.TextArea.TextView.VisualLines[2].Elements.OfType<CheckboxElement>().Single().Toggle();
        Assert.AreEqual(expected, editor.Text);
    });

    private static void WithEditor(string text, Action<MarkdownEditor, OpenDocument> action, double height = Tall) =>
        UserInterface.Run(() =>
        {
            using var folder = new TemporaryFolder();
            var document = new OpenDocument(folder.Write("note.md", text));
            var editor = new MarkdownEditor { FontSize = 15, Width = 860, Height = height };
            editor.SetPalette(Palette.Light);
            // A window cannot be higher than the screen, but what is in it can.
            var window = new Window { Content = new Canvas { Children = { editor } }, ShowActivated = false };
            window.Show();
            try
            {
                editor.Show(document);
                editor.UpdateLayout();
                action(editor, document);
            }
            finally
            {
                window.Close();
            }
        });

    private static bool IsInsideCharacter(MarkdownEditor editor, int offset) =>
        offset < editor.Document.TextLength && char.IsLowSurrogate(editor.Document.GetCharAt(offset));

    private static void Type(MarkdownEditor editor, string text) => editor.TextArea.PerformTextInput(text);

    private static bool HasHiddenText(MarkdownEditor editor, int line)
    {
        editor.UpdateLayout();
        return editor.TextArea.TextView.VisualLines
            .Single(visual => visual.FirstDocumentLine.LineNumber == line)
            .Elements.OfType<HiddenElement>().Any();
    }

    private static List<TableElement> Tables(MarkdownEditor editor)
    {
        editor.UpdateLayout();
        return [.. editor.TextArea.TextView.VisualLines.SelectMany(line => line.Elements).OfType<TableElement>()];
    }

    /// <summary>Everything that decides how the lines on screen look.</summary>
    private static List<string> Describe(MarkdownEditor editor) =>
        [.. from line in editor.TextArea.TextView.VisualLines
            from element in line.Elements
            let style = element.TextRunProperties
            select $"{line.FirstDocumentLine.LineNumber}-{line.LastDocumentLine.LineNumber} {element.GetType().Name}"
                + $" at {element.VisualColumn}, {element.DocumentLength} long, {style.Typeface.FontFamily.FamilyMaps.FirstOrDefault()?.Target}"
                + $" {style.Typeface.Weight} {style.Typeface.Style} {style.FontRenderingEmSize:0.00} {style.ForegroundBrush}"
                + $" {style.TextDecorations?.Count}: {editor.Document.GetText(line.StartOffset + element.RelativeTextOffset, element.DocumentLength)}"];

    private static void WritePicture(string path)
    {
        var picture = new DrawingVisual();
        using (var drawing = picture.RenderOpen())
        {
            drawing.DrawRectangle(new LinearGradientBrush(Colors.SteelBlue, Colors.Orange, 30), null, new Rect(0, 0, 100, 60));
        }
        var bitmap = new RenderTargetBitmap(100, 60, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
