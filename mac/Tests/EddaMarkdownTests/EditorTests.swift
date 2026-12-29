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
>
> | Quoted | Table |
> |---|---|
> | [link](a.md) | b |

```swift
let weight = 4.2 // **not bold**
```

---

The end.

"""

/// Repeatable random numbers (xorshift), so a failure can be run again.
struct Seeded: RandomNumberGenerator {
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
        XCTAssertFalse(try hidden(1))
        XCTAssertTrue(try hidden(10))
        editor.setSelectedRange(NSRange(location: 12, length: 0))
        XCTAssertTrue(try hidden(1))
        XCTAssertFalse(try hidden(10))
    }

    func testCheckboxesToggleOneCharacterAndUndo() throws {
        let editor = editor("- [ ] a\n- [x] b\n\nend")
        let task = try XCTUnwrap(editor.model.analysis.spans.first { $0.type == 11 })
        editor.toggle(task)
        XCTAssertEqual(editor.string, "- [x] a\n- [x] b\n\nend")
        editor.undoManager?.undo()
        XCTAssertEqual(editor.string, "- [ ] a\n- [x] b\n\nend")
    }

    func testTheCaretMovesLikeInAPlainTextView() throws {
        let text = "one two **three** four\nnext"
        let anywhere = NSRange(location: NSNotFound, length: 0)
        func compose(_ view: NSTextView) {
            view.setMarkedText("ka", selectedRange: NSRange(location: 2, length: 0), replacementRange: anywhere)
        }
        let actions: [String: (NSTextView) -> Void] = [
            "type": { $0.insertText("x", replacementRange: anywhere) },
            "accent": { $0.insertText("é", replacementRange: NSRange(location: 4, length: 1)) },
            "correct": { $0.insertText("zz", replacementRange: NSRange(location: 1, length: 1)) },
            "compose": compose,
            "commit": { compose($0); $0.insertText("か", replacementRange: anywhere) },
            "unmark": { compose($0); $0.unmarkText() },
            "delete": { $0.deleteBackward(nil) },
            "delete word": { $0.deleteWordBackward(nil) },
            "delete rest": { $0.deleteToEndOfParagraph(nil) },
            "transpose": { $0.transpose(nil) },
            "return": { $0.insertNewline(nil) },
        ]
        for (name, action) in actions {
            for selection in [NSRange(location: 5, length: 0), NSRange(location: 3, length: 4)] {
                let plain = NSTextView(usingTextLayoutManager: false)
                plain.isRichText = false
                plain.allowsUndo = true
                plain.string = text
                let results = [plain, editor(text)].map { view in
                    let window = NSWindow(contentRect: .zero, styleMask: [.titled], backing: .buffered, defer: true)
                    window.isReleasedWhenClosed = false
                    window.contentView = view
                    view.setSelectedRange(selection)
                    action(view)
                    var states = ["\(view.string) \(view.selectedRange())"]
                    view.undoManager?.undo()
                    states.append("\(view.string) \(view.selectedRange())")
                    return states
                }
                XCTAssertEqual(results[0], results[1], "\(name) at \(selection)")
            }
        }
    }

    func testMergingKeepsTheCaret() {
        let editor = editor("one\ntwo\nthree")
        editor.setSelectedRange(NSRange(location: 9, length: 0))
        editor.merge("zero\none\ntwo\nthree")
        XCTAssertEqual(editor.string, "zero\none\ntwo\nthree")
        XCTAssertEqual(editor.selectedRange().location, 14)
    }

    func testMergingKeepsEmojiWhole() {
        let editor = editor("a🐈b")
        editor.merge("a🐕b")
        XCTAssertEqual(Array(editor.text.substring(from: 0).utf16), Array("a🐕b".utf16))
    }

    /// Where each line of the document is drawn.
    private func fragments(_ editor: EditorView) throws -> [NSRect] {
        let manager = try layOut(editor)
        var result: [NSRect] = []
        manager.enumerateLineFragments(forGlyphRange: NSRange(location: 0, length: manager.numberOfGlyphs)) { rect, _, _, _, _ in
            result.append(rect.offsetBy(dx: editor.textContainerOrigin.x, dy: editor.textContainerOrigin.y))
        }
        return result
    }

    func testEveryTableRowIsDrawnAndClickable() throws {
        for (quote, end) in [("", "\n"), ("", "\r\n"), ("> ", "\n"), ("> > ", "\r\n")] {
            let lines = ["|a|b|", "|-|-|", "|[x](https://a.dev)|", "|y|z|"].map { quote + $0 }
            // The table is the end of the file, without a line break.
            let editor = editor("text\(end)\(end)" + lines.joined(separator: end))
            let rows = try fragments(editor).suffix(4)
            guard rows.count == 4 else { return XCTFail("\(rows.count) lines for \(quote.debugDescription) \(end.debugDescription)") }
            XCTAssertEqual(rows.map { $0.height > 5 }, [true, false, true, true])
            let text = editor.string as NSString
            func click(_ row: Int, right: CGFloat) throws -> Int {
                let rect = rows[rows.startIndex + row]
                return try XCTUnwrap(editor.cell(at: NSPoint(x: rect.minX + right, y: rect.midY))).location
            }
            let short = text.range(of: ".dev)|")
            XCTAssertEqual(try click(2, right: 400), NSMaxRange(short), "the missing cell stays on its row")
            XCTAssertEqual(try click(3, right: 400), text.range(of: "|z|").location + 2)
            let left = rows[rows.startIndex + 2].minX + 5 + CGFloat(quote.filter { $0 == ">" }.count) * Theme.quoteIndent
            let middle = rows[rows.startIndex + 2].midY
            XCTAssertEqual(editor.link(at: NSPoint(x: left + 13, y: middle)), .web(URL(string: "https://a.dev")!))
            XCTAssertNil(editor.link(at: NSPoint(x: left + 300, y: middle)))
        }
    }

    func testReferenceLinksInTablesFollowTheirDefinition() throws {
        let editor = editor("")
        for address in ["https://one.dev", "https://two.dev"] {
            editor.load("text\n\n|[label][ref]|\n|-|\n\n[ref]: \(address)\n", folder: nil)
            let row = try fragments(editor)[2]
            XCTAssertEqual(editor.link(at: NSPoint(x: row.minX + 25, y: row.midY)), .web(URL(string: address)!))
        }
        for (label, isLink) in [("a", true), ("b", false)] {
            editor.load("text\n\n|[alpha][a]|\n|-|\n|[beta][b]|\n\n[\(label)]: https://a.dev\n", folder: nil)
            let row = try fragments(editor)[2]
            XCTAssertEqual(editor.link(at: NSPoint(x: row.minX + 25, y: row.midY)) != nil, isLink)
        }
    }

    func testTablesThatDoNotMatchTheirSourceStaySource() throws {
        for text in ["|a|b|\n|-|-|\n|x\u{2028}y|z|\n\nend", "|a|\u{85}b|\n|-|-|\n|x|z|\n\nend", "- |a|b|\n  |-|-|\n  |x|z|\n\nend"] {
            let editor = editor(text)
            XCTAssertTrue(editor.model.analysis.spans.contains { $0.type == 14 })
            XCTAssertTrue(editor.model.tables.isEmpty, text.debugDescription)
            _ = try layOut(editor)
            editor.cacheDisplay(in: editor.bounds, to: try XCTUnwrap(editor.bitmapImageRepForCachingDisplay(in: editor.bounds)))
        }
    }

    func testHiddenLinesKeepTheirPlace() throws {
        XCTAssertEqual(try fragments(editor("a\n\n---")).count, 3)
        for part in ["bold", "**bold**", "## bold", "---", "> **a**\n> b", "|a|\n|-|\n|b|", "```\ncode\n```"] {
            let editor = editor("a\n\n\(part)\n\nend")
            let text = editor.string as NSString
            let lines = text.lines(in: NSRange(location: 0, length: text.length))
            _ = try layOut(editor)
            func currentLine() -> Int? { lines.lastIndex { $0.location <= editor.selectedRange().location } }
            for (step, move) in [(1, editor.moveDown), (-1, editor.moveUp)] {
                for _ in 1..<lines.count {
                    let before = try XCTUnwrap(currentLine())
                    move(nil)
                    XCTAssertEqual(currentLine(), before + step, part.debugDescription)
                }
            }
        }
    }

    func testOnlyTheLinkItselfOpens() throws {
        let editor = editor("text\n\nsee [x](https://a.dev)\n- [ ] task")
        let rects = try fragments(editor)
        let left = rects[2].minX + 5
        let see = ("see " as NSString).size(withAttributes: editor.theme.attributes).width
        XCTAssertEqual(editor.link(at: NSPoint(x: left + see + 3, y: rects[2].minY + 8)), .web(URL(string: "https://a.dev")!))
        XCTAssertNil(editor.link(at: NSPoint(x: left + 300, y: rects[2].minY + 8)))
        XCTAssertNotNil(editor.task(at: NSPoint(x: left + 6, y: rects[3].minY + 8)))
        XCTAssertNil(editor.task(at: NSPoint(x: left + 300, y: rects[3].minY + 8)))
    }

    func testTheOldCaretLineHidesItsSyntaxAfterAnEditElsewhere() throws {
        let editor = editor("**one**\n\n\n\nend")
        editor.setSelectedRange(NSRange(location: 3, length: 0))
        let manager = try layOut(editor)
        XCTAssertFalse(manager.propertyForGlyph(at: 1).contains(.null))
        // Undo and redo change text away from the caret like this.
        editor.perform(Edits.insert("x", over: NSRange(location: editor.text.length, length: 0)))
        _ = try layOut(editor)
        XCTAssertTrue(manager.propertyForGlyph(at: 1).contains(.null))
    }

    func testTextStaysInPlaceWhenTheCaretLeavesALine() throws {
        let editor = editor("intro\n\n- [ ] task\n\nlast")
        let manager = try layOut(editor)
        let last = manager.glyphIndexForCharacter(at: editor.text.length - 1)
        let place = manager.lineFragmentRect(forGlyphAt: last, effectiveRange: nil, withoutAdditionalLayout: true)
        editor.toggle(try XCTUnwrap(editor.model.analysis.spans.first { $0.type == 11 }))
        editor.setSelectedRange(NSRange(location: editor.text.length, length: 0))
        XCTAssertEqual(manager.lineFragmentRect(forGlyphAt: last, effectiveRange: nil, withoutAdditionalLayout: true), place)
    }

    /// Gives a click to the view under it. The window itself ignores events while it is not on screen.
    private func click(_ point: NSPoint, in editor: EditorView, _ modifiers: NSEvent.ModifierFlags = []) throws {
        window.setContentSize(NSSize(width: 760, height: 600))
        let place = editor.convert(point, to: nil)
        let content = try XCTUnwrap(window.contentView)
        let target = try XCTUnwrap(content.hitTest(try XCTUnwrap(content.superview).convert(place, from: nil)))
        for type in [NSEvent.EventType.leftMouseUp, .leftMouseDown] {
            let event = try XCTUnwrap(NSEvent.mouseEvent(
                with: type, location: place, modifierFlags: modifiers, timestamp: ProcessInfo.processInfo.systemUptime,
                windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1))
            // Handling the press waits for the release, so that one goes first.
            if type == .leftMouseUp { NSApp.postEvent(event, atStart: false) } else { target.mouseDown(with: event) }
        }
        // Checkboxes and links do not wait for it.
        while NSApp.nextEvent(matching: .leftMouseUp, until: .distantPast, inMode: .eventTracking, dequeue: true) != nil {}
    }

    func testClicksReachCheckboxesLinksCellsAndText() throws {
        _ = NSApplication.shared
        let editor = editor("intro\n\n- [ ] task\n\nsee [x](https://a.dev)\n\n|a|b|\n|-|-|\n|one|two|\n\nlast line")
        let lines = try fragments(editor)
        let left = lines[0].minX + 5
        var followed: [Link] = []
        editor.onFollow = { followed.append($0) }
        func point(_ line: Int, _ x: CGFloat) -> NSPoint { NSPoint(x: left + x, y: lines[line].minY + 9) }

        try click(point(2, 6), in: editor)
        XCTAssertTrue(editor.string.contains("- [x] task"))
        XCTAssertEqual(editor.selectedRange().location, 0, "the caret stays, so the box stays a box")

        let see = ("see " as NSString).size(withAttributes: editor.theme.attributes).width
        try click(point(4, see + 3), in: editor, .command)
        XCTAssertEqual(followed, [.web(URL(string: "https://a.dev")!)])

        try click(point(8, 12), in: editor)
        let text = editor.string as NSString
        XCTAssertEqual(editor.selectedRange().location, NSMaxRange(text.range(of: "one")))
        XCTAssertNil(editor.cell(at: point(8, 12)), "the table shows its source now")

        let end = try XCTUnwrap(try fragments(editor).last)
        try click(NSPoint(x: end.minX + 300, y: end.midY), in: editor)
        XCTAssertEqual(editor.selectedRange().location, text.length)
        XCTAssertEqual(followed.count, 1)
    }

    func testAllSelectionsShowTheirSource() throws {
        let editor = editor("**a**\n**b**\n**c**\n\nend")
        editor.setSelectedRanges([NSRange(location: 2, length: 1), NSRange(location: 14, length: 1)].map(NSValue.init), affinity: .downstream, stillSelecting: false)
        XCTAssertTrue(editor.model.isRevealed(NSRange(location: 12, length: 2)))
    }

    func testPastedAndDroppedTextFitsTheDocument() throws {
        let editor = editor("a\r\nb")
        let pasteboard = NSPasteboard(name: .init("edda-test"))
        defer { pasteboard.releaseGlobally() }
        pasteboard.clearContents()
        pasteboard.setString("1\n2\n", forType: .string)
        XCTAssertTrue(editor.readSelection(from: pasteboard))
        XCTAssertEqual(Array(editor.string.utf8), Array("1\r\n2\r\na\r\nb".utf8))
        editor.insertText("x\ny", replacementRange: NSRange(location: 0, length: 0))
        XCTAssertEqual(Array(editor.string.utf8), Array("x\r\ny1\r\n2\r\na\r\nb".utf8))
        editor.undoManager?.undo()
        XCTAssertEqual(Array(editor.string.utf8), Array("a\r\nb".utf8))
    }

    /// The average time to type a character and draw the result, in seconds.
    private func typingTime(in editor: EditorView, at location: Int) throws -> Double {
        editor.setSelectedRange(NSRange(location: location, length: 0))
        func draw() throws {
            editor.scrollRangeToVisible(editor.selectedRange())
            // A window that is not on screen does not draw by itself.
            let bitmap = try XCTUnwrap(editor.bitmapImageRepForCachingDisplay(in: editor.visibleRect))
            editor.cacheDisplay(in: editor.visibleRect, to: bitmap)
        }
        try draw()
        let count = 20
        let start = CFAbsoluteTimeGetCurrent()
        for _ in 0..<count {
            editor.insertText("a", replacementRange: editor.selectedRange())
            try draw()
        }
        let time = (CFAbsoluteTimeGetCurrent() - start) / Double(count)
        print(String(format: "Typing: %.1f ms per key", time * 1000))
        return time
    }

    /// The budget is for release builds. Debug builds only have to avoid big mistakes.
    private var typingBudget: Double {
        #if DEBUG
        0.15
        #else
        0.016
        #endif
    }

    func testTypingInALargeDocumentIsFast() throws {
        let editor = editor(String(repeating: sample.replacingOccurrences(of: "---\ntitle: Cat notes\n---\n", with: ""), count: 400))
        XCTAssertGreaterThan(editor.string.utf8.count, 300_000)
        let middle = (editor.string as NSString).range(of: "The end", range: NSRange(location: 150_000, length: 5_000))
        XCTAssertLessThan(try typingTime(in: editor, at: middle.location), typingBudget)
    }

    func testTypingBesideAHugeTableIsFast() throws {
        let rows = (0..<18_000).map { "| row \($0) | value |\n" }.joined()
        let editor = editor("intro\n\n| a | b |\n|---|---|\n" + rows)
        XCTAssertLessThan(try typingTime(in: editor, at: 2), typingBudget)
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
