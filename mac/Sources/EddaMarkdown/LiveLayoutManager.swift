import AppKit
import CEdda

/// Hides Markdown syntax while laying out text, and draws what stands in for it.
final class LiveLayoutManager: NSLayoutManager, NSLayoutManagerDelegate {
    let model: LiveModel
    let pictures: Pictures
    var styler = Styler(theme: Theme()) { didSet { forgetTables(measured: true) } }
    /// Layouts by table position, valid until the next edit or width change.
    private var layouts: [Int: TableLayout] = [:]
    private var layoutWidth: CGFloat = 0
    /// Layouts by table source, so an edit elsewhere does not measure every table again.
    private let measured = NSCache<NSString, TableLayout>()

    init(model: LiveModel, pictures: Pictures) {
        self.model = model
        self.pictures = pictures
        super.init()
        measured.totalCostLimit = 32 << 20
        delegate = self
        allowsNonContiguousLayout = true
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    private var source: NSString { (textStorage?.string ?? "") as NSString }
    private var width: CGFloat {
        guard let container = textContainers.first else { return 0 }
        return container.size.width - 2 * container.lineFragmentPadding
    }

    func forgetTables(measured all: Bool) {
        layouts = [:]
        if all { measured.removeAllObjects() }
    }

    func layout(of table: Table) -> TableLayout {
        if layoutWidth != width {
            layoutWidth = width
            forgetTables(measured: true)
        }
        if let layout = layouts[table.range.location] { return layout }
        let key = table.identity(in: source, model.analysis) as NSString
        let layout = measured.object(forKey: key)
            ?? TableLayout(table, analysis: model.analysis, source: source, styler: styler, width: width - table.indent)
        measured.setObject(layout, forKey: key, cost: layout.cost)
        layouts[table.range.location] = layout
        return layout
    }

    /// The characters that really changed in the edit being processed.
    var editedCharacters: NSRange?

    /// Styling after an edit widens the edited range to whole lines, and the text view would put
    /// the caret at its end. So report the characters as edited, and the rest only as outdated.
    override func processEditing(
        for storage: NSTextStorage, edited actions: NSTextStorageEditActions, range: NSRange, changeInLength delta: Int,
        invalidatedRange invalidated: NSRange
    ) {
        super.processEditing(
            for: storage, edited: actions, range: editedCharacters ?? range, changeInLength: delta,
            invalidatedRange: NSUnionRange(range, invalidated))
        editedCharacters = nil
    }

    /// Lays lines out again after they started or stopped showing their source.
    func refresh(_ range: NSRange) {
        // This can go beyond the range. Lines without a layout count with a guessed height, and
        // everything below them would move.
        var outdated = range
        invalidateGlyphs(forCharacterRange: outdated, changeInLength: 0, actualCharacterRange: &outdated)
        invalidateLayout(forCharacterRange: outdated, actualCharacterRange: &outdated)
        ensureLayout(forCharacterRange: outdated)
    }

    // MARK: Hiding

    func layoutManager(
        _ manager: NSLayoutManager, shouldGenerateGlyphs glyphs: UnsafePointer<CGGlyph>,
        properties: UnsafePointer<NSLayoutManager.GlyphProperty>, characterIndexes: UnsafePointer<Int>,
        font: NSFont, forGlyphRange range: NSRange
    ) -> Int {
        let characters = NSRange(
            location: characterIndexes[0], length: characterIndexes[range.length - 1] - characterIndexes[0] + 1)
        var items = Array(model.concealed(in: characters))[...]
        guard !items.isEmpty else { return 0 }

        var newGlyphs = Array(UnsafeBufferPointer(start: glyphs, count: range.length))
        var newProperties = Array(UnsafeBufferPointer(start: properties, count: range.length))
        for position in 0..<range.length {
            let character = characterIndexes[position]
            while let item = items.first, NSMaxRange(item.range) <= character { items.removeFirst() }
            guard let item = items.first else { break }
            guard item.range.contains(character) else { continue }
            let first = character == item.range.location
            switch item.look {
            case .bullet:
                newGlyphs[position] = font.glyph(for: "•") ?? newGlyphs[position]
            case .checkbox, .quote:
                newProperties[position] = first ? .controlCharacter : .null
            case .hidden(let isAtLineStart):
                newProperties[position] = first && isAtLineStart ? .controlCharacter : .null
            }
        }
        manager.setGlyphs(
            newGlyphs, properties: newProperties, characterIndexes: characterIndexes, font: font,
            forGlyphRange: range)
        return range.length
    }

    private func item(at character: Int) -> Concealed? {
        model.concealed(in: NSRange(location: character, length: 1)).first { _ in true }
    }

    func layoutManager(
        _ manager: NSLayoutManager, shouldUse action: NSLayoutManager.ControlCharacterAction,
        forControlCharacterAt index: Int
    ) -> NSLayoutManager.ControlCharacterAction {
        switch item(at: index)?.look {
        case .checkbox, .quote, .hidden: .whitespace
        default: action
        }
    }

    func layoutManager(
        _ manager: NSLayoutManager, boundingBoxForControlGlyphAt glyph: Int, for container: NSTextContainer,
        proposedLineFragment: NSRect, glyphPosition: NSPoint, characterIndex: Int
    ) -> NSRect {
        let width: CGFloat = switch item(at: characterIndex)?.look {
        case .quote(let depth): CGFloat(depth) * Theme.quoteIndent
        case .checkbox: styler.theme.checkboxSize
        default: 0
        }
        return NSRect(x: glyphPosition.x, y: glyphPosition.y, width: width, height: proposedLineFragment.height)
    }

    func layoutManager(
        _ manager: NSLayoutManager, shouldSetLineFragmentRect rect: UnsafeMutablePointer<NSRect>,
        lineFragmentUsedRect used: UnsafeMutablePointer<NSRect>, baselineOffset: UnsafeMutablePointer<CGFloat>,
        in container: NSTextContainer, forGlyphRange glyphs: NSRange
    ) -> Bool {
        guard let (table, line) = model.table(at: characterIndexForGlyph(at: glyphs.location)) else { return false }
        let height = Table.row(ofLine: line).map { layout(of: table).heights[$0] } ?? 1
        rect.pointee.size.height = height
        used.pointee.size.height = height
        baselineOffset.pointee = height
        return true
    }

    // MARK: Drawing

    override func drawBackground(forGlyphRange glyphs: NSRange, at origin: NSPoint) {
        enumerateLineFragments(forGlyphRange: glyphs) { rect, _, container, lineGlyphs, _ in
            let padding = container.lineFragmentPadding
            let characters = self.characterRange(forGlyphRange: lineGlyphs, actualGlyphRange: nil)
            let line = rect.offsetBy(dx: origin.x, dy: origin.y).insetBy(dx: padding, dy: 0)
            self.drawLine(characters, glyphs: lineGlyphs, in: line)
        }
        super.drawBackground(forGlyphRange: glyphs, at: origin)
    }

    private func drawLine(_ characters: NSRange, glyphs: NSRange, in line: NSRect) {
        if let (table, number) = model.table(at: characters.location) {
            drawQuoteBars(table.depth, in: line)
            let origin = NSPoint(x: line.minX + table.indent, y: line.minY)
            if let row = Table.row(ofLine: number) { layout(of: table).draw(row: row, at: origin) }
            return
        }
        // Lines that hide everything lay out only their line break, so look at the whole paragraph.
        let paragraph = source.lineRange(for: NSRange(location: characters.location, length: 0))
        if model.span(of: EDDA_CODE_BLOCK, overlapping: paragraph) != nil {
            Theme.codeBackground.setFill()
            line.fill(using: .sourceOver)
        }
        for item in model.concealed(in: paragraph) {
            switch item.look {
            case .quote(let depth):
                drawQuoteBars(depth, in: line)
            case .checkbox(let checked) where characters.contains(item.range.location):
                let glyph = glyphIndexForCharacter(at: item.range.location)
                let x = line.minX - (textContainers[0].lineFragmentPadding) + location(forGlyphAt: glyph).x
                drawCheckbox(checked, at: NSPoint(x: x, y: line.minY + 1))
            default:
                break
            }
        }
        if let rule = model.span(of: EDDA_RULE, overlapping: paragraph), !model.isRevealed(rule.range) {
            Theme.line.setFill()
            NSRect(x: line.minX, y: line.midY, width: line.width, height: 1).fill(using: .sourceOver)
        }
        if NSMaxRange(characters) == NSMaxRange(paragraph), let picture = pictures.on(line: paragraph.location) {
            pictures.draw(picture, at: NSPoint(x: line.minX, y: line.maxY - picture.space + Pictures.gap))
        }
    }

    private func drawQuoteBars(_ depth: Int, in line: NSRect) {
        Theme.line.setFill()
        for level in 0..<depth {
            NSRect(x: line.minX + CGFloat(level) * Theme.quoteIndent, y: line.minY, width: 3, height: line.height)
                .fill(using: .sourceOver)
        }
    }

    private func drawCheckbox(_ checked: Bool, at origin: NSPoint) {
        let color: NSColor = checked ? .controlAccentColor : .secondaryLabelColor
        let configuration = NSImage.SymbolConfiguration(pointSize: styler.theme.size, weight: .regular)
            .applying(.init(paletteColors: [color]))
        let name = checked ? "checkmark.square" : "square"
        guard let symbol = NSImage(systemSymbolName: name, accessibilityDescription: nil)?
            .withSymbolConfiguration(configuration) else { return }
        symbol.draw(
            in: NSRect(origin: origin, size: symbol.size),
            from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
    }
}

private extension NSFont {
    func glyph(for character: Character) -> CGGlyph? {
        var units = Array(String(character).utf16)
        var glyphs = [CGGlyph](repeating: 0, count: units.count)
        return CTFontGetGlyphsForCharacters(self, &units, &glyphs, units.count) ? glyphs[0] : nil
    }
}
