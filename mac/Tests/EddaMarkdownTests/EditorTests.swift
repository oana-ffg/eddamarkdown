import XCTest
@testable import EddaMarkdown

let sample = """
---
title: Cat notes
---
# Cat weights 🐈

Weighed **every Sunday** with the *kitchen* scale, never `by hand`. See [the guide](guide.md) or https://example.com/cats. ~~Old scale~~

| Cat | Weight | Notes |
|:----|-------:|:-----:|
| **Mia** | 4,2 kg | Eats well |
| Bo | 5,1 kg | On a diet since the last visit, with smaller portions in the evening and more play<br>Next check in `May` |
| Æsa | | |

## To do

- [x] Buy food
- [ ] Clean the scale, which is a longer item that should wrap onto the next line and stay lined up with its own text
- Plain item
  - Nested item
1. First
2. Second

> A quote that is long enough to wrap onto a second line, so the bar beside it has to continue all the way down.
> > Nested quote

```swift
let weight = 4.2 // **not bold**
```

---

The end.

"""

/// Repeatable random numbers (xorshift), so a failure can be run again.
private struct Seeded: RandomNumberGenerator {
    var state: UInt64

    mutating func next() -> UInt64 {
        state ^= state << 13
        state ^= state >> 7
        state ^= state << 17
        return state
    }
}

final class EditorTests: XCTestCase {
    private var window: NSWindow!

    private func editor(_ text: String, width: CGFloat = 760, height: CGFloat = 1150) -> EditorView {
        let editor = EditorView.make()
        editor.frame = NSRect(x: 0, y: 0, width: width, height: height)
        let scroll = NSScrollView(frame: editor.frame)
        scroll.documentView = editor
        window = NSWindow(contentRect: editor.frame, styleMask: [.titled], backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = scroll
        editor.load(text, folder: nil)
        return editor
    }

    private func layOut(_ editor: EditorView) throws -> NSLayoutManager {
        let manager = try XCTUnwrap(editor.layoutManager)
        manager.ensureLayout(for: try XCTUnwrap(editor.textContainer))
        return manager
    }

    func testTheTextIsNeverChanged() throws {
        let text = sample.replacingOccurrences(of: "\n", with: "\r\n") + "trailing  \r\n\n\t"
        let editor = editor(text)
        _ = try layOut(editor)
        for position in stride(from: 0, to: text.utf16.count, by: 7) {
            editor.setSelectedRange(NSRange(location: position, length: 0))
        }
        XCTAssertEqual(Array(editor.string.utf16), Array(text.utf16))
        XCTAssertFalse(editor.undoManager?.canUndo ?? false)
    }

    /// Styling only what changed has to give the same result as styling everything.
    func testIncrementalStylingMatchesAFreshDocument() throws {
        let editor = editor(sample)
        let seed = UInt64.random(in: 1...UInt64.max)
        var random = Seeded(state: seed)
        let pieces = ["*", "**", "`", "```\n", "\n", "\n\n", "|", "> ", "- ", "# ", "x", " ", "---\n", "[a](b)", "🐈", "\r\n", "<br>"]
        for step in 0..<400 {
            let length = (editor.string as NSString).length
            let at = Int.random(in: 0...length, using: &random)
            let removed = min(length - at, step % 3 == 0 ? Int.random(in: 0...6, using: &random) : 0)
            let range = (editor.string as NSString).rangeOfComposedCharacterSequences(for: NSRange(location: at, length: removed))
            editor.setSelectedRange(range)
            editor.perform(Edits.insert(pieces.randomElement(using: &random)!, over: range))
            guard step % 8 == 0 else { continue }
            let fresh = self.editor(editor.string)
            let (one, two) = (try XCTUnwrap(editor.textStorage), try XCTUnwrap(fresh.textStorage))
            if !one.isEqual(to: two) {
                for index in 0..<one.length where !NSDictionary(dictionary: one.attributes(at: index, effectiveRange: nil))
                    .isEqual(to: two.attributes(at: index, effectiveRange: nil)) {
                    let line = (editor.string as NSString).substring(with: (editor.string as NSString).lineRange(for: NSRange(location: index, length: 0)))
                    return XCTFail("""
                        Seed \(seed), step \(step): the style differs at \(index), in line \(line.debugDescription)
                        \(one.attributes(at: index, effectiveRange: nil))
                        \(two.attributes(at: index, effectiveRange: nil))
                        """)
                }
            }
        }
    }

    func testSyntaxShowsOnlyOnTheCaretLine() throws {
        let editor = editor("**one**\n\n**two**\n")
        editor.setSelectedRange(NSRange(location: 2, length: 0))
        func hidden(_ character: Int) throws -> Bool {
            let manager = try layOut(editor)
            return manager.propertyForGlyph(at: manager.glyphIndexForCharacter(at: character)).contains(.null)
        }
        XCTAssertFalse(try hidden(0))
        XCTAssertTrue(try hidden(9))
        editor.setSelectedRange(NSRange(location: 12, length: 0))
        XCTAssertTrue(try hidden(0))
        XCTAssertFalse(try hidden(9))
    }

    func testCheckboxesToggleOneCharacterAndUndo() throws {
        let editor = editor("- [ ] a\n- [x] b\n\nend")
        let task = try XCTUnwrap(editor.model.analysis.spans.first { $0.type == 11 })
        editor.toggle(task)
        XCTAssertEqual(editor.string, "- [x] a\n- [x] b\n\nend")
        editor.undoManager?.undo()
        XCTAssertEqual(editor.string, "- [ ] a\n- [x] b\n\nend")
    }

    func testMergingKeepsTheCaret() {
        let editor = editor("one\ntwo\nthree")
        editor.setSelectedRange(NSRange(location: 9, length: 0))
        editor.merge("zero\none\ntwo\nthree")
        XCTAssertEqual(editor.string, "zero\none\ntwo\nthree")
        XCTAssertEqual(editor.selectedRange().location, 14)
    }

    func testTypingInALargeDocumentIsFast() throws {
        let editor = editor(String(repeating: sample.replacingOccurrences(of: "---\ntitle: Cat notes\n---\n", with: ""), count: 400))
        XCTAssertGreaterThan(editor.string.utf8.count, 300_000)
        let middle = (editor.string as NSString).range(of: "The end", range: NSRange(location: 150_000, length: 5_000))
        editor.setSelectedRange(NSRange(location: middle.location, length: 0))
        var slowest = 0.0, total = 0.0
        for _ in 0..<40 {
            let start = CFAbsoluteTimeGetCurrent()
            editor.insertText("a", replacementRange: editor.selectedRange())
            editor.scrollRangeToVisible(editor.selectedRange())
            window.displayIfNeeded()
            let time = CFAbsoluteTimeGetCurrent() - start
            slowest = max(slowest, time)
            total += time
        }
        print(String(format: "Typing: %.1f ms on average, %.1f ms at worst", total / 40 * 1000, slowest * 1000))
        XCTAssertLessThan(total / 40, 0.016)
    }

    /// Set EDDA_SNAPSHOTS to a folder to write pictures of the editor there.
    func testSnapshots() throws {
        guard let folder = ProcessInfo.processInfo.environment["EDDA_SNAPSHOTS"] else { return }
        for (name, appearance) in [("light", NSAppearance.Name.aqua), ("dark", .darkAqua)] {
            for (state, caret) in [("reading", "The end"), ("table", "On a diet")] {
                let editor = editor(sample)
                window.appearance = NSAppearance(named: appearance)
                editor.setSelectedRange((sample as NSString).range(of: caret))
                editor.setSelectedRange(NSRange(location: editor.selectedRange().location, length: 0))
                _ = try layOut(editor)
                editor.sizeToFit()
                let bitmap = try XCTUnwrap(editor.bitmapImageRepForCachingDisplay(in: editor.bounds))
                editor.cacheDisplay(in: editor.bounds, to: bitmap)
                try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
                    .write(to: URL(filePath: "\(folder)/mac-\(state)-\(name).png"))
            }
        }
    }
}
