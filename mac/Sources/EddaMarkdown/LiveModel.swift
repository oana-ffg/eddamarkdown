import AppKit
import CEdda

/// Source text that is shown as something else while the caret is on another line.
struct Concealed {
    enum Look {
        /// At the start of a line, something without width stays, or the line itself would vanish.
        case hidden(isAtLineStart: Bool)
        case bullet
        case checkbox(checked: Bool)
        case quote(depth: Int)
    }

    var range: NSRange
    var look: Look
}

/// A table and where its lines and cells are. Source line 1 is the `|---|` line, so source line
/// `n` shows table row `n - 1` below the header.
struct Table {
    /// Complete lines, without the last line break.
    var range: NSRange
    var lines: [NSRange]
    /// The same lines with the last line break.
    var paragraphs: NSRange
    var columns: Int
    /// Positions of its cell spans in the analysis, row by row.
    var cells: [Int] = []
    /// Positions of its link and image spans in the analysis.
    var links: [Int] = []

    /// Equal for tables that look and behave the same. The source alone does not tell, because
    /// reference links are defined elsewhere in the document.
    func identity(in text: NSString, _ analysis: Analysis) -> String {
        let links = links.map { position in
            let span = analysis.spans[position]
            return "\(Int(span.start) - range.location) \(span.range.length) \(span.type) \(analysis.destination(of: span))"
        }
        return ([text.substring(with: range)] + links).joined(separator: "\0")
    }
    /// How many quotes it is in.
    var depth: Int

    var indent: CGFloat { CGFloat(depth) * Theme.quoteIndent }

    /// `nil` when the table cannot be drawn in place of its source, because it shares a line with something else.
    init?(_ span: EddaSpan, in text: NSString) {
        paragraphs = text.lineRange(for: span.range)
        let before = text.substring(with: NSRange(location: paragraphs.location, length: Int(span.start) - paragraphs.location))
        guard before.allSatisfy({ " \t>".contains($0) }) else { return nil }
        depth = before.count { $0 == ">" }
        columns = Int(span.b)
        lines = text.lines(in: paragraphs)
        // Unicode has line breaks that Markdown does not know.
        guard let last = lines.last, lines.count == Int(span.a) + 1 else { return nil }
        range = NSRange(location: paragraphs.location, length: NSMaxRange(last) - paragraphs.location)
    }

    /// The table row on a source line, or `nil` for the `|---|` line.
    static func row(ofLine line: Int) -> Int? {
        line == 1 ? nil : max(0, line - 1)
    }
}

/// What the editor knows about the document: its structure and which lines show their source.
final class LiveModel {
    private(set) var analysis = Analysis()
    private(set) var concealed: [Concealed] = []
    private(set) var tables: [Table] = []
    /// Whole lines. Everything in it shows its Markdown source.
    var revealed = NSRange(location: 0, length: 0)

    /// Analyzes the text again after an edit and returns the range whose look may have changed.
    func update(_ text: NSString, edited: NSRange, delta: Int) -> NSRange {
        let old = analysis.spans
        analysis = Analysis(of: text)
        collect(text)
        let changed = Self.difference(old, analysis.spans, delta: delta)
        // A new line break also starts a new line after the edit.
        let touched = NSRange(location: edited.location, length: edited.length + 1)
        let range = changed.map { NSUnionRange($0, touched) } ?? touched
        let whole = NSRange(location: 0, length: text.length)
        return text.lineRange(for: range.intersection(whole) ?? NSRange(location: text.length, length: 0))
    }

    /// The lines a selection touches, with the whole table if it touches one.
    func lines(touching selection: NSRange, in text: NSString) -> NSRange {
        let lines = text.lineRange(for: selection)
        return tables.reduce(lines) { result, table in
            let touches = selection.location <= NSMaxRange(table.range) && NSMaxRange(selection) >= table.range.location
            return touches ? NSUnionRange(result, text.lineRange(for: table.range)) : result
        }
    }

    /// Shows the source where the text was edited, because the caret follows. The lines that showed it
    /// before still do, until the selection has settled and they are laid out again.
    func reveal(afterEdit range: NSRange, delta: Int, in text: NSString) {
        let caret = NSRange(location: NSMaxRange(range), length: 0)
        guard revealed.length > 0 else { return revealed = lines(touching: caret, in: text) }
        let oldEnd = NSMaxRange(range) - delta
        func moved(_ place: Int) -> Int { place >= oldEnd ? place + delta : min(place, range.location) }
        let before = NSRange(location: moved(revealed.location), length: 0)
        let after = NSRange(location: moved(NSMaxRange(revealed)), length: 0)
        revealed = lines(touching: [before, after].reduce(caret, NSUnionRange), in: text)
    }

    func isRevealed(_ range: NSRange) -> Bool {
        NSIntersectionRange(range, revealed).length > 0
    }

    /// The items to conceal that overlap a range, in order.
    func concealed(in range: NSRange) -> some Sequence<Concealed> {
        let first = concealed.partitioningIndex { NSMaxRange($0.range) > range.location }
        return concealed[first...]
            .prefix { $0.range.location < NSMaxRange(range) }
            .lazy.filter { !self.isRevealed($0.range) }
    }

    /// The concealed table on a character's line, and which of its lines that is.
    func table(at index: Int) -> (table: Table, line: Int)? {
        let position = tables.partitioningIndex { NSMaxRange($0.paragraphs) > index }
        guard position < tables.count, tables[position].range.location <= index,
              !isRevealed(tables[position].range),
              let line = tables[position].lines.lastIndex(where: { $0.location <= index }) else { return nil }
        return (tables[position], line)
    }

    /// The innermost span of one of these kinds around a character.
    func span(at index: Int, kinds: [Int]) -> EddaSpan? {
        analysis.spans.last { kinds.contains($0.type) && $0.range.contains(index) }
    }

    /// The first span of this kind that covers any part of a range.
    func span(of kind: Int, overlapping range: NSRange) -> EddaSpan? {
        analysis.spans.first { $0.type == kind && NSIntersectionRange($0.range, range).length > 0 }
    }

    private func collect(_ text: NSString) {
        concealed = []
        tables = []
        var marker = NSRange(location: 0, length: 0)
        var table: Table?
        func finishTable() {
            if let table { tables.append(table) }
            table = nil
        }
        func hide(_ range: NSRange) {
            let before = range.location == 0 ? nil : UnicodeScalar(text.character(at: range.location - 1))
            let isAtLineStart = range.location == 0 || before.map(CharacterSet.newlines.contains) == true
            concealed.append(Concealed(range: range, look: .hidden(isAtLineStart: isAtLineStart)))
        }
        func conceal(_ range: NSRange, _ look: Concealed.Look) {
            concealed.append(Concealed(range: range, look: look))
        }
        for (position, span) in analysis.spans.enumerated() {
            switch span.type {
            case EDDA_MARKER, EDDA_RULE:
                hide(span.range)
            case EDDA_LIST_MARKER:
                marker = span.range
                if span.a == 0, span.b == 0 { conceal(span.range, .bullet) }
            case EDDA_TASK:
                // The checkbox stands in for the bullet as well.
                conceal(NSUnionRange(marker, span.range), .checkbox(checked: span.a == 1))
            case EDDA_QUOTE_MARKER:
                conceal(span.range, .quote(depth: Int(span.a)))
            case EDDA_TABLE:
                finishTable()
                table = Table(span, in: text)
            case EDDA_TABLE_CELL:
                table?.cells.append(position)
            case EDDA_LINK, EDDA_IMAGE:
                if let end = table.map({ NSMaxRange($0.range) }), Int(span.end) <= end { table?.links.append(position) }
            default:
                break
            }
        }
        finishTable()
        // Tables hide complete lines, so whatever is inside them needs no item of its own.
        concealed.removeAll { item in
            let next = tables.partitioningIndex { NSMaxRange($0.range) > item.range.location }
            return next < tables.count && tables[next].range.location <= item.range.location
        }
        tables.flatMap(\.lines).forEach(hide)
        concealed.sort { $0.range.location < $1.range.location }
    }

    /// Finds the spans that differ, skipping the equal ones at both ends. Spans after the edit
    /// moved by `delta`.
    static func difference(_ old: [EddaSpan], _ new: [EddaSpan], delta: Int) -> NSRange? {
        let shared = min(old.count, new.count)
        var start = 0
        while start < shared, same(old[start], new[start], delta: 0) { start += 1 }
        var end = 0
        while end < shared - start, same(old[old.count - 1 - end], new[new.count - 1 - end], delta: delta) { end += 1 }

        var range: NSRange?
        func include(_ lower: Int, _ upper: Int) {
            let part = NSRange(location: max(0, lower), length: max(0, upper - max(0, lower)))
            range = range.map { NSUnionRange($0, part) } ?? part
        }
        for span in new[start..<(new.count - end)] { include(Int(span.start), Int(span.end)) }
        // An old span may lie before or after the edit, so cover both places.
        for span in old[start..<(old.count - end)] {
            include(Int(span.start) + min(0, delta), Int(span.end) + max(0, delta))
        }
        return range
    }

    private static func same(_ old: EddaSpan, _ new: EddaSpan, delta: Int) -> Bool {
        guard Int(old.start) + delta == Int(new.start), Int(old.end) + delta == Int(new.end),
              old.kind == new.kind, old.align == new.align else { return false }
        // For links, these are positions in the string table and do not affect the look.
        return old.type == EDDA_LINK || old.type == EDDA_IMAGE || (old.a == new.a && old.b == new.b)
    }
}

extension NSString {
    /// The lines in a range, without their line breaks.
    func lines(in range: NSRange) -> [NSRange] {
        var lines: [NSRange] = []
        var at = range.location
        while at < NSMaxRange(range) {
            var (next, end) = (0, 0)
            getLineStart(nil, end: &next, contentsEnd: &end, for: NSRange(location: at, length: 0))
            lines.append(NSRange(location: at, length: min(end, NSMaxRange(range)) - at))
            at = next
        }
        return lines
    }
}

extension Array {
    /// The first index where the predicate holds, if it is false before and true from there on.
    func partitioningIndex(where predicate: (Element) -> Bool) -> Int {
        var (low, high) = (0, count)
        while low < high {
            let middle = (low + high) / 2
            if predicate(self[middle]) { high = middle } else { low = middle + 1 }
        }
        return low
    }
}

extension NSRange {
    /// The parts of this range that are not in another one.
    func subtracting(_ other: NSRange) -> [NSRange] {
        guard let shared = intersection(other), shared.length > 0 else { return length > 0 ? [self] : [] }
        return [
            NSRange(location: location, length: shared.location - location),
            NSRange(location: NSMaxRange(shared), length: NSMaxRange(self) - NSMaxRange(shared)),
        ].filter { $0.length > 0 }
    }
}
