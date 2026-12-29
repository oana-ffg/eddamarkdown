import Foundation

/// A replacement in the source, and where the selection goes.
struct Edit: Equatable {
    var range: NSRange
    var text: String
    var selection: NSRange
}

/// Markdown-aware edits, as plain functions of the text and selection.
enum Edits {
    private static let item = try! NSRegularExpression(
        pattern: #"^((?:[ \t]*>[ \t]?)*[ \t]*)([-*+]|(\d{1,9})([.)]))([ \t]+)(\[[ xX]\][ \t]+)?"#)
    private static let quote = try! NSRegularExpression(pattern: #"^(?:[ \t]*>[ \t]?)+"#)

    /// The line break used in the text, or a plain one if it has none.
    static func lineBreak(in text: NSString) -> String {
        let first = text.rangeOfCharacter(from: CharacterSet(charactersIn: "\r\n"))
        guard first.location != NSNotFound, text.character(at: first.location) == 13 else { return "\n" }
        let next = NSMaxRange(first)
        return next < text.length && text.character(at: next) == 10 ? "\r\n" : "\r"
    }

    private static func line(at index: Int, in text: NSString) -> NSRange {
        var (start, end) = (0, 0)
        text.getLineStart(&start, end: nil, contentsEnd: &end, for: NSRange(location: index, length: 0))
        return NSRange(location: start, length: end - start)
    }

    /// Return in a list or quote continues it, or ends it on an empty item. `nil` means a plain line break.
    static func newLine(in text: NSString, at caret: NSRange) -> Edit? {
        let line = line(at: caret.location, in: text)
        let content = text.substring(with: line) as NSString
        let whole = NSRange(location: 0, length: content.length)
        let match = item.firstMatch(in: content as String, range: whole)
        guard let prefix = match?.range ?? quote.firstMatch(in: content as String, range: whole)?.range,
              caret.location >= line.location + prefix.length else { return nil }

        if content.substring(from: prefix.length).allSatisfy(\.isWhitespace) {
            return Edit(range: line, text: "", selection: NSRange(location: line.location, length: 0))
        }
        var next = content.substring(with: prefix)
        if let match {
            func part(_ group: Int) -> String {
                let range = match.range(at: group)
                return range.location == NSNotFound ? "" : content.substring(with: range)
            }
            let marker = Int(part(3)).map { "\($0 + 1)\(part(4))" } ?? part(2)
            next = part(1) + marker + part(5) + (part(6).isEmpty ? "" : "[ ] ")
        }
        return insert(lineBreak(in: text) + next, over: caret)
    }

    static func insert(_ text: String, over range: NSRange) -> Edit {
        Edit(range: range, text: text, selection: NSRange(location: range.location + text.utf16.count, length: 0))
    }

    /// Adds `mark` around the selection, or removes it when it is already there.
    static func toggle(_ mark: String, in text: NSString, around selection: NSRange) -> Edit {
        let length = mark.utf16.count
        let outer = NSRange(location: selection.location - length, length: selection.length + 2 * length)
        let selected = text.substring(with: selection)
        if outer.location >= 0, NSMaxRange(outer) <= text.length,
           text.substring(with: outer) == mark + selected + mark, !isPartOfLongerMark(mark, outer, text) {
            return Edit(range: outer, text: selected, selection: NSRange(location: outer.location, length: selection.length))
        }
        return Edit(
            range: selection, text: mark + selected + mark,
            selection: NSRange(location: selection.location + length, length: selection.length))
    }

    /// In `**word**`, the inner `*` signs are not emphasis.
    private static func isPartOfLongerMark(_ mark: String, _ outer: NSRange, _ text: NSString) -> Bool {
        guard mark == "*", outer.location > 0, text.character(at: outer.location - 1) == 42 else { return false }
        let triple = outer.location > 1 && text.character(at: outer.location - 2) == 42
        return !triple
    }

    /// Turns the selection into a link and selects the part to fill in.
    static func link(in text: NSString, around selection: NSRange) -> Edit {
        let selected = text.substring(with: selection)
        let isAddress = selected.hasPrefix("https://") || selected.hasPrefix("http://")
        let result = isAddress ? "[](\(selected))" : "[\(selected)]()"
        let caret = isAddress || selected.isEmpty ? 1 : selected.utf16.count + 3
        return Edit(range: selection, text: result, selection: NSRange(location: selection.location + caret, length: 0))
    }

    /// Moves list items one level in or out. `nil` when the selection does not start in a list.
    static func indent(in text: NSString, _ selection: NSRange, outward: Bool) -> Edit? {
        let first = line(at: selection.location, in: text)
        let start = text.substring(with: first)
        guard let match = item.firstMatch(in: start, range: NSRange(location: 0, length: first.length)) else { return nil }
        // Content of a nested item has to line up with its parent's text.
        let step = match.range(at: 2).length + 1
        let whole = text.lineRange(for: selection)
        let result = NSMutableString(string: text.substring(with: whole))
        var (firstShift, shift) = (0, 0)
        // From the back, so earlier positions stay right.
        for line in result.lines(in: NSRange(location: 0, length: result.length)).reversed() where line.length > 0 {
            if outward {
                let spaces = result.substring(with: line).prefix { $0 == " " }.count
                firstShift = -min(step, spaces)
                result.deleteCharacters(in: NSRange(location: line.location, length: -firstShift))
            } else {
                firstShift = step
                result.insert(String(repeating: " ", count: step), at: line.location)
            }
            shift += firstShift
        }
        let location = max(whole.location, selection.location + firstShift)
        let end = max(location, NSMaxRange(selection) + shift)
        return Edit(range: whole, text: result as String, selection: NSRange(location: location, length: end - location))
    }

    /// Text from elsewhere gets the document's line breaks, and loses NUL characters, which no
    /// text file can hold.
    static func fit(_ new: String, into text: NSString) -> String {
        guard new.utf16.contains(where: { $0 == 0 || $0 == 10 || $0 == 13 }) else { return new }
        let plain = new.replacingOccurrences(of: "\0", with: "")
            .replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        let wanted = lineBreak(in: text)
        return wanted == "\n" ? plain : plain.replacingOccurrences(of: "\n", with: wanted)
    }
}
