import AppKit
import CEdda

/// The measured grid of one table at one width.
final class TableLayout {
    private static let padding = NSSize(width: 10, height: 5)
    private var rows: [[NSAttributedString]] = []
    private(set) var widths: [CGFloat] = []
    private(set) var heights: [CGFloat] = []

    init(_ table: Table, analysis: Analysis, source: NSString, styler: Styler, width: CGFloat) {
        for (number, position) in table.cells.enumerated() {
            let span = analysis.spans[position]
            let next = number + 1 < table.cells.count ? table.cells[number + 1] : analysis.spans.count
            let content = analysis.spans[(position + 1)..<next].prefix { $0.end <= span.end }
            if span.b == 0 { rows.append([]) }
            rows[rows.count - 1].append(Self.text(of: span, content, analysis, source, styler))
        }
        measure(columns: table.columns, width: width)
    }

    private static func text(
        of cell: EddaSpan, _ spans: ArraySlice<EddaSpan>, _ analysis: Analysis, _ source: NSString, _ styler: Styler
    ) -> NSAttributedString {
        let offset = Int(cell.start)
        var attributes = styler.theme.attributes
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = [.left, .center, .right][Int(cell.align)]
        attributes[.paragraphStyle] = paragraph
        if cell.a == 0 { attributes[.font] = NSFont.systemFont(ofSize: styler.theme.size, weight: .semibold) }
        let text = NSMutableAttributedString(string: source.substring(with: cell.range), attributes: attributes)
        styler.apply(spans, to: text, in: NSRange(location: 0, length: text.length), offset: offset)
        for span in spans where span.type == EDDA_LINK {
            let range = NSRange(location: Int(span.start) - offset, length: span.range.length)
            text.addAttribute(.linkDestination, value: analysis.destination(of: span), range: range)
        }
        // From the back, so earlier positions stay right.
        for span in spans.sorted(by: { $0.start > $1.start }) {
            let range = NSRange(location: Int(span.start) - offset, length: span.range.length)
            if span.type == EDDA_MARKER { text.deleteCharacters(in: range) }
            if span.type == EDDA_LINE_BREAK { text.replaceCharacters(in: range, with: "\n") }
        }
        text.mutableString.replaceOccurrences(
            of: "\\|", with: "|", range: NSRange(location: 0, length: text.length))
        return text
    }

    private func measure(columns: Int, width: CGFloat) {
        let padding = Self.padding
        var natural = [CGFloat](repeating: 0, count: columns)
        for row in rows {
            for (column, cell) in row.enumerated() {
                natural[column] = max(natural[column], ceil(cell.size().width) + 2 * padding.width + 1)
            }
        }
        widths = Self.fit(natural, into: width)
        heights = rows.map { row in
            let content = zip(row, widths).map { cell, width in
                cell.boundingRect(
                    with: NSSize(width: max(1, width - 2 * padding.width), height: .greatestFiniteMagnitude),
                    options: [.usesLineFragmentOrigin, .usesFontLeading]
                ).height
            }
            return ceil(content.max() ?? 0) + 2 * padding.height
        }
    }

    /// Narrow columns keep their natural width, and wide ones share what is left.
    static func fit(_ natural: [CGFloat], into width: CGFloat) -> [CGFloat] {
        guard natural.reduce(0, +) > width else { return natural }
        var result = natural
        var open = Array(natural.indices)
        var left = width
        while !open.isEmpty {
            let share = left / CGFloat(open.count)
            let narrow = open.filter { natural[$0] <= share }
            if narrow.isEmpty {
                for column in open { result[column] = floor(share) }
                break
            }
            left -= narrow.reduce(0) { $0 + natural[$1] }
            open.removeAll { natural[$0] <= share }
        }
        return result
    }

    func draw(row: Int, at origin: NSPoint) {
        let height = heights[row]
        var x = origin.x
        for (cell, width) in zip(rows[row], widths) {
            let box = NSRect(x: x, y: origin.y, width: width, height: height)
            if row == 0 {
                Theme.codeBackground.setFill()
                box.fill(using: .sourceOver)
            }
            cell.draw(
                with: box.insetBy(dx: Self.padding.width, dy: Self.padding.height),
                options: [.usesLineFragmentOrigin, .usesFontLeading])
            x += width
        }
        drawLines(around: row, from: origin, to: x)
    }

    /// Each line once, because they are translucent.
    private func drawLines(around row: Int, from origin: NSPoint, to right: CGFloat) {
        let height = heights[row]
        Theme.line.setFill()
        var edges = [NSRect(x: origin.x, y: origin.y, width: right - origin.x, height: 1)]
        if row == rows.count - 1 {
            edges.append(NSRect(x: origin.x, y: origin.y + height - 1, width: right - origin.x, height: 1))
        }
        var x = origin.x
        for width in widths {
            edges.append(NSRect(x: x, y: origin.y + 1, width: 1, height: height - 1))
            x += width
        }
        edges.append(NSRect(x: right - 1, y: origin.y + 1, width: 1, height: height - 1))
        for edge in edges { edge.fill(using: .sourceOver) }
    }

    /// The column at a horizontal position. Positions outside the grid give the nearest one.
    func column(at x: CGFloat) -> Int {
        var edge: CGFloat = 0
        let column = widths.firstIndex { width in
            edge += width
            return x < edge
        }
        return column ?? widths.count - 1
    }

    /// Where the link drawn at a point leads. The point is relative to the top left corner of the row.
    func link(at point: NSPoint, row: Int) -> String? {
        guard point.x >= 0, point.x < widths.reduce(0, +) else { return nil }
        let column = column(at: point.x)
        let text = NSTextStorage(attributedString: rows[row][column])
        let container = NSTextContainer(
            size: NSSize(width: widths[column] - 2 * Self.padding.width, height: .greatestFiniteMagnitude))
        container.lineFragmentPadding = 0
        let manager = NSLayoutManager()
        manager.addTextContainer(container)
        text.addLayoutManager(manager)
        let left = widths[..<column].reduce(0, +)
        let inside = NSPoint(x: point.x - left - Self.padding.width, y: point.y - Self.padding.height)
        guard let character = manager.character(at: inside, in: container) else { return nil }
        return text.attribute(.linkDestination, at: character, effectiveRange: nil) as? String
    }

    /// Roughly the bytes it takes to keep this.
    var cost: Int { rows.joined().reduce(0) { $0 + 500 + 10 * $1.length } }
}

private extension NSAttributedString.Key {
    static let linkDestination = NSAttributedString.Key("EddaLinkDestination")
}

extension NSLayoutManager {
    /// The character drawn exactly at a point.
    func character(at point: NSPoint, in container: NSTextContainer) -> Int? {
        guard numberOfGlyphs > 0 else { return nil }
        let glyph = glyphIndex(for: point, in: container)
        let box = boundingRect(forGlyphRange: NSRange(location: glyph, length: 1), in: container)
        return box.contains(point) ? characterIndexForGlyph(at: glyph) : nil
    }
}
