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
            rows[rows.count - 1].append(Self.text(of: span, content, source, styler, header: span.a == 0))
        }
        measure(columns: table.columns, width: width)
    }

    private static func text(
        of cell: EddaSpan, _ spans: ArraySlice<EddaSpan>, _ source: NSString, _ styler: Styler, header: Bool
    ) -> NSAttributedString {
        let offset = Int(cell.start)
        var attributes = styler.theme.attributes
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = [.left, .center, .right][Int(cell.align)]
        attributes[.paragraphStyle] = paragraph
        if header { attributes[.font] = NSFont.systemFont(ofSize: styler.theme.size, weight: .semibold) }
        let text = NSMutableAttributedString(string: source.substring(with: cell.range), attributes: attributes)
        styler.apply(spans, to: text, in: NSRange(location: 0, length: text.length), offset: offset)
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
            Theme.line.setStroke()
            NSBezierPath.stroke(box.insetBy(dx: 0.5, dy: 0.5).offsetBy(dx: -0.5, dy: -0.5))
            cell.draw(
                with: box.insetBy(dx: Self.padding.width, dy: Self.padding.height),
                options: [.usesLineFragmentOrigin, .usesFontLeading])
            x += width
        }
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
}
