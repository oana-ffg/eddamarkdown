using System.Diagnostics;
using EddaMarkdown.Editor;
using ICSharpCode.AvalonEdit.Document;

namespace EddaMarkdown.Tests;

/// <summary>In these texts, <c>‸</c> marks the caret, and two of them mark a selection.</summary>
[TestClass]
public class EditsTests
{
    [TestMethod]
    [DataRow("- one‸", "- one\n- ‸")]
    [DataRow("a\r\n  9. nine‸\r\nb", "a\r\n  9. nine\r\n  10. ‸\r\nb")]
    [DataRow("- [x] done‸", "- [x] done\n- [ ] ‸")]
    [DataRow("> quote‸", "> quote\n> ‸")]
    [DataRow("> - a‸b", "> - a\n> - ‸b")]
    public void ReturnContinuesListsAndQuotes(string before, string after) => Assert.AreEqual(after, NewLine(before));

    [TestMethod]
    [DataRow("- one\n- ‸\nx", "- one\n‸\nx")]
    [DataRow("- [ ] ‸", "‸")]
    public void ReturnEndsAnEmptyItem(string before, string after) => Assert.AreEqual(after, NewLine(before));

    [TestMethod]
    [DataRow("plain‸")]
    [DataRow("‸- one")]
    [DataRow("**bold**‸")]
    [DataRow("‸")]
    public void ReturnElsewhereIsPlain(string before) => Assert.IsNull(NewLine(before));

    [TestMethod]
    [DataRow("**", "a ‸word‸ b", "a **‸word‸** b")]
    [DataRow("**", "a **‸word‸** b", "a ‸word‸ b")]
    [DataRow("*", "**‸word‸**", "***‸word‸***")]
    [DataRow("*", "***‸word‸***", "**‸word‸**")]
    [DataRow("*", "‸", "*‸*")]
    public void MarksToggle(string mark, string before, string after) =>
        Assert.AreEqual(after, Apply(before, (text, start, length) => Edits.Toggle(mark, text, start, length)));

    [TestMethod]
    [DataRow("‸name‸", "[name](‸)")]
    [DataRow("‸https://a.dev‸", "[‸](https://a.dev)")]
    [DataRow("‸", "[‸]()")]
    public void LinksPutTheCaretInThePartToFillIn(string before, string after) => Assert.AreEqual(after, Apply(before, Edits.Link));

    [TestMethod]
    [DataRow("- a\n- b‸\n", false, "- a\n  - b‸\n")]
    [DataRow("1. ‸a\n\n2. b‸\nc", false, "   1. ‸a\n\n   2. b‸\nc")]
    [DataRow("  - a‸", true, "- a‸")]
    [DataRow("- a‸", true, "- a‸")]
    [DataRow("‸- a\n ‸  xyz", true, "‸- a\n‸ xyz")]
    [DataRow("plain‸", false, null)]
    public void ItemsMoveInAndOut(string before, bool outward, string? after) =>
        Assert.AreEqual(after, Apply(before, (text, start, length) => Edits.Indent(text, start, length, outward)));

    [TestMethod]
    public void LargeAndDeepTextIsFast()
    {
        var watch = Stopwatch.StartNew();
        var quotes = string.Concat(Enumerable.Repeat("> ", 60));
        Assert.AreEqual(quotes + "text\n" + quotes + "‸", NewLine(quotes + "text‸"));
        var list = new TextDocument(string.Concat(Enumerable.Repeat("- nearly thirty characters.\n", 10_000)));
        Assert.IsNotNull(Edits.Indent(list, 0, list.TextLength, outward: false));
        Assert.IsLessThan(500, watch.ElapsedMilliseconds);
    }

    [TestMethod]
    [DataRow("a\nb\r\nc\rd", "x\r\ny", "a\r\nb\r\nc\r\nd")]
    [DataRow("a\r\nb", "x", "a\nb")]
    [DataRow("a\r\nb", "x\ry", "a\rb")]
    [DataRow("a\0b", "x", "ab")]
    public void TextFromElsewhereIsAdapted(string pasted, string document, string expected) =>
        Assert.AreEqual(expected, Edits.Adapt(pasted, new TextDocument(document)));

    [TestMethod]
    public void ColumnsShareTheWidth()
    {
        CollectionAssert.AreEqual(new[] { 50.0, 60 }, ColumnWidths.Fit([10, 10], [50, 60], 200));
        CollectionAssert.AreEqual(new[] { 62.5, 187.5 }, ColumnWidths.Fit([50, 100], [100, 450], 250));
        CollectionAssert.AreEqual(new[] { 50.0, 150 }, ColumnWidths.Fit([100, 300], [100, 500], 200));
    }

    private static string? NewLine(string marked) => Apply(marked, Edits.NewLine);

    private static string? Apply(string marked, Func<TextDocument, int, int, Edit?> action)
    {
        var parts = marked.Split('‸');
        var document = new TextDocument(string.Concat(parts));
        if (action(document, parts[0].Length, parts.Length == 3 ? parts[1].Length : 0) is not { } edit)
        {
            return null;
        }
        document.Replace(edit.Start, edit.Length, edit.Text);
        var result = document.Text;
        if (edit.SelectionLength > 0)
        {
            result = result.Insert(edit.SelectionStart + edit.SelectionLength, "‸");
        }
        return result.Insert(edit.SelectionStart, "‸");
    }
}
