import XCTest
@testable import EddaMarkdown

final class EditsTests: XCTestCase {
    /// `‸` marks the caret, and two of them mark a selection.
    private func parse(_ marked: String) -> (NSString, NSRange) {
        let parts = marked.components(separatedBy: "‸")
        let start = parts[0].utf16.count
        let length = parts.count == 3 ? parts[1].utf16.count : 0
        return (parts.joined() as NSString, NSRange(location: start, length: length))
    }

    private func apply(_ edit: Edit, to text: NSString) -> String {
        let result = NSMutableString(string: text.replacingCharacters(in: edit.range, with: edit.text))
        if edit.selection.length > 0 { result.insert("‸", at: NSMaxRange(edit.selection)) }
        result.insert("‸", at: edit.selection.location)
        return result as String
    }

    private func newLine(_ marked: String) -> String? {
        let (text, caret) = parse(marked)
        return Edits.newLine(in: text, at: caret).map { apply($0, to: text) }
    }

    func testReturnContinuesLists() {
        XCTAssertEqual(newLine("- one‸"), "- one\n- ‸")
        XCTAssertEqual(newLine("a\r\n  9. nine‸\r\nb"), "a\r\n  9. nine\r\n  10. ‸\r\nb")
        XCTAssertEqual(newLine("- [x] done‸"), "- [x] done\n- [ ] ‸")
        XCTAssertEqual(newLine("> quote‸"), "> quote\n> ‸")
        XCTAssertEqual(newLine("> - a‸b"), "> - a\n> - ‸b")
    }

    func testReturnEndsAnEmptyItem() {
        XCTAssertEqual(newLine("- one\n- ‸\nx"), "- one\n‸\nx")
        XCTAssertEqual(newLine("- [ ] ‸"), "‸")
    }

    func testReturnElsewhereIsPlain() {
        XCTAssertNil(newLine("plain‸"))
        XCTAssertNil(newLine("‸- one"))
        XCTAssertNil(newLine("**bold**‸"))
        XCTAssertNil(newLine("‸"))
    }

    func testMarksToggle() {
        func toggle(_ mark: String, _ marked: String) -> String {
            let (text, selection) = parse(marked)
            return apply(Edits.toggle(mark, in: text, around: selection), to: text)
        }
        XCTAssertEqual(toggle("**", "a ‸word‸ b"), "a **‸word‸** b")
        XCTAssertEqual(toggle("**", "a **‸word‸** b"), "a ‸word‸ b")
        XCTAssertEqual(toggle("*", "**‸word‸**"), "***‸word‸***")
        XCTAssertEqual(toggle("*", "***‸word‸***"), "**‸word‸**")
        XCTAssertEqual(toggle("*", "‸"), "*‸*")
    }

    func testLinks() {
        func link(_ marked: String) -> String {
            let (text, selection) = parse(marked)
            return apply(Edits.link(in: text, around: selection), to: text)
        }
        XCTAssertEqual(link("‸name‸"), "[name](‸)")
        XCTAssertEqual(link("‸https://a.dev‸"), "[‸](https://a.dev)")
        XCTAssertEqual(link("‸"), "[‸]()")
    }

    func testIndenting() throws {
        func indent(_ marked: String, outward: Bool = false) throws -> String {
            let (text, selection) = parse(marked)
            return apply(try XCTUnwrap(Edits.indent(in: text, selection, outward: outward)), to: text)
        }
        XCTAssertEqual(try indent("- a\n- b‸\n"), "- a\n  - b‸\n")
        XCTAssertEqual(try indent("1. ‸a\n\n2. b‸\nc"), "   1. ‸a\n\n   2. b‸\nc")
        XCTAssertEqual(try indent("  - a‸", outward: true), "- a‸")
        XCTAssertEqual(try indent("- a‸", outward: true), "- a‸")
        XCTAssertEqual(try indent("‸- a\n ‸  xyz", outward: true), "‸- a\n‸ xyz")
        XCTAssertNil(Edits.indent(in: "plain", NSRange(location: 0, length: 0), outward: false))
    }

    func testLargeAndDeepTextIsFast() {
        let start = Date()
        let quotes = String(repeating: "> ", count: 60)
        XCTAssertEqual(newLine(quotes + "text‸"), quotes + "text\n" + quotes + "‸")
        let list = String(repeating: "- nearly thirty characters.\n", count: 10_000) as NSString
        XCTAssertNotNil(Edits.indent(in: list, NSRange(location: 0, length: list.length), outward: false))
        XCTAssertLessThan(Date().timeIntervalSince(start), 0.5)
    }

    func testNewTextFitsTheDocument() {
        XCTAssertEqual(Edits.fit("a\nb\r\nc", into: "x\r\ny"), "a\r\nb\r\nc")
        XCTAssertEqual(Edits.fit("a\r\nb", into: "x"), "a\nb")
        XCTAssertEqual(Edits.fit("a\nb\0", into: "x\ry"), "a\rb")
        XCTAssertEqual(newLine("- one\r- two‸"), "- one\r- two\r- ‸")
    }

    func testLinkTargets() {
        let folder = URL(filePath: "/notes/sub", directoryHint: .isDirectory)
        XCTAssertEqual(Link("../a%20b.md#part", from: folder), .file(URL(filePath: "/notes/a b.md")))
        XCTAssertEqual(Link("https://a.dev/x", from: folder), .web(URL(string: "https://a.dev/x")!))
        XCTAssertNil(Link("javascript:alert(1)", from: folder))
        XCTAssertNil(Link("file:///etc/passwd", from: folder))
        XCTAssertNil(Link("#heading", from: folder))
    }

    func testColumnsShareTheWidth() {
        XCTAssertEqual(TableLayout.fit([50, 60], into: 200), [50, 60])
        XCTAssertEqual(TableLayout.fit([50, 400, 300], into: 250), [50, 100, 100])
    }
}
