import AppKit
import CEdda

/// The live-preview editor. Its text is always the exact Markdown source.
final class EditorView: NSTextView, NSTextStorageDelegate {
    let model = LiveModel()
    let pictures = Pictures()
    private var live: LiveLayoutManager!
    /// Called when the user changed the text.
    var onEdit: () -> Void = {}
    var onFollow: (Link) -> Void = { _ in }
    private var isTrackingMouse = false
    private var pictureWidth: CGFloat = 0

    var theme = Theme() {
        didSet {
            guard theme != oldValue else { return }
            live.styler = Styler(theme: theme)
            typingAttributes = theme.attributes
            restyle()
        }
    }

    /// Pictures may come from these folders and from the document's own.
    var projects: [URL] = [] {
        didSet {
            guard projects != oldValue else { return }
            pictures.projects = projects
            pictures.forget()
            restyle()
        }
    }

    static func make() -> EditorView {
        let container = NSTextContainer(size: NSSize(width: 0, height: CGFloat.greatestFiniteMagnitude))
        container.widthTracksTextView = true
        let editor = EditorView(frame: .zero, textContainer: container)
        editor.configure(container)
        return editor
    }

    private func configure(_ container: NSTextContainer) {
        live = LiveLayoutManager(model: model, pictures: pictures)
        container.replaceLayoutManager(live)
        // Replacing the manager detaches the storage, and views own neither, so connect a new one.
        let storage = textStorage ?? NSTextStorage()
        if live.textStorage == nil { storage.addLayoutManager(live) }
        storage.delegate = self

        isRichText = false
        allowsUndo = true
        usesFindBar = true
        isIncrementalSearchingEnabled = true
        isVerticallyResizable = true
        autoresizingMask = [.width]
        maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: .greatestFiniteMagnitude)
        // The source must stay exactly as typed.
        isAutomaticQuoteSubstitutionEnabled = false
        isAutomaticDashSubstitutionEnabled = false
        isAutomaticTextReplacementEnabled = false
        isAutomaticSpellingCorrectionEnabled = false
        isAutomaticLinkDetectionEnabled = false
        typingAttributes = theme.attributes
        drawsBackground = true
        backgroundColor = .textBackgroundColor
    }

    private var source: NSString { string as NSString }

    /// The text exactly as stored. Converting it to a Swift string would replace broken characters.
    var text: NSString { textStorage?.mutableString ?? "" }

    // MARK: Loading

    /// Shows a document from the start.
    func load(_ text: String, folder: URL?) {
        pictures.folder = folder
        pictures.forget()
        replaceAll(with: text)
        setSelectedRange(NSRange(location: 0, length: 0))
        scroll(.zero)
    }

    /// Takes over another program's changes without moving the caret or the view.
    func merge(_ text: String) {
        let (old, new) = (source, text as NSString)
        let shared = min(old.length, new.length)
        var start = 0
        while start < shared, old.character(at: start) == new.character(at: start) { start += 1 }
        var end = 0
        while end < shared - start,
              old.character(at: old.length - 1 - end) == new.character(at: new.length - 1 - end) { end += 1 }
        // Two emoji can share half of their units. Replace whole ones.
        if start > 0, UTF16.isLeadSurrogate(old.character(at: start - 1)) { start -= 1 }
        if end > 0, UTF16.isTrailSurrogate(old.character(at: old.length - end)) { end -= 1 }
        let range = NSRange(location: start, length: old.length - end - start)
        let part = new.substring(with: NSRange(location: start, length: new.length - end - start))
        let caret = selectedRange().location
        // `old` follows the text storage, so its length is only right before the change.
        let shift = new.length - old.length
        textStorage?.replaceCharacters(in: range, with: part)
        undoManager?.removeAllActions()
        // The text view does not always keep the caret at the same text by itself.
        let place = caret <= start ? caret
            : caret >= NSMaxRange(range) ? caret + shift
            : min(caret, start + (part as NSString).length)
        setSelectedRange(NSRange(location: place, length: 0))
    }

    private func replaceAll(with text: String) {
        model.revealed = NSRange(location: 0, length: 0)
        textStorage?.replaceCharacters(in: NSRange(location: 0, length: source.length), with: text)
        undoManager?.removeAllActions()
    }

    // MARK: Styling

    func textStorage(
        _ storage: NSTextStorage, willProcessEditing actions: NSTextStorageEditActions, range: NSRange,
        changeInLength delta: Int
    ) {
        guard actions.contains(.editedCharacters) else { return }
        let text = storage.string as NSString
        let changed = model.update(text, edited: range, delta: delta)
        live.editedCharacters = range
        live.forgetTables(measured: false)
        pictures.update(model.analysis, in: text, width: textWidth)
        // The caret follows the edit, so its line shows its source right away.
        model.revealed = model.lines(touching: NSRange(location: NSMaxRange(range), length: 0), in: text)
        style(changed, in: storage)
    }

    private func style(_ range: NSRange, in storage: NSTextStorage) {
        storage.setAttributes(theme.attributes, range: range)
        Styler(theme: theme).apply(model.analysis.spans, to: storage, in: range)
        indentParagraphs(in: range, of: storage)
    }

    /// Lines up wrapped list items, quotes and code, and makes room for pictures.
    private func indentParagraphs(in range: NSRange, of storage: NSTextStorage) {
        let text = storage.string as NSString
        for span in model.analysis.spans {
            guard let part = span.range.intersection(range), part.length > 0 else { continue }
            let line = text.lineRange(for: NSRange(location: Int(span.start), length: 0))
            let paragraph = (storage.attribute(.paragraphStyle, at: line.location, effectiveRange: nil)
                as? NSParagraphStyle)?.mutableCopy() as? NSMutableParagraphStyle ?? theme.paragraph
            switch span.type {
            case EDDA_LIST_MARKER:
                paragraph.headIndent = indentList(span, line, storage)
            case EDDA_QUOTE_MARKER:
                paragraph.headIndent = CGFloat(span.a) * Theme.quoteIndent
            case EDDA_CODE_BLOCK:
                paragraph.firstLineHeadIndent = Theme.codeIndent
                paragraph.headIndent = Theme.codeIndent
                storage.addAttribute(.paragraphStyle, value: paragraph, range: text.lineRange(for: part))
                continue
            case EDDA_IMAGE:
                guard let picture = pictures.on(line: line.location) else { continue }
                paragraph.paragraphSpacing = picture.space
            default:
                continue
            }
            storage.addAttribute(.paragraphStyle, value: paragraph, range: line)
        }
    }

    /// Widens the spaces before a list marker and returns where the item's text starts.
    private func indentList(_ span: EddaSpan, _ line: NSRange, _ storage: NSTextStorage) -> CGFloat {
        let nesting = NSRange(location: line.location, length: Int(span.start) - line.location)
        if nesting.length > 0 { storage.addAttribute(.kern, value: Theme.nestingKern, range: nesting) }
        let space = (" " as NSString).size(withAttributes: [.font: theme.body]).width
        let marker = span.b == 1
            ? theme.checkboxSize
            : storage.attributedSubstring(from: span.range).size().width
        return storage.attributedSubstring(from: nesting).size().width + marker + space
    }

    private func restyle() {
        guard let textStorage else { return }
        pictures.update(model.analysis, in: source, width: textWidth)
        textStorage.beginEditing()
        style(NSRange(location: 0, length: textStorage.length), in: textStorage)
        textStorage.endEditing()
    }

    private var textWidth: CGFloat {
        guard let textContainer else { return 0 }
        return textContainer.size.width - 2 * textContainer.lineFragmentPadding
    }

    /// Keeps lines readable in wide windows.
    override func setFrameSize(_ size: NSSize) {
        let margin = max(24, ((size.width - Theme.maximumTextWidth) / 2).rounded())
        if textContainerInset.width != margin { textContainerInset = NSSize(width: margin, height: 24) }
        super.setFrameSize(size)
        // Pictures are fitted to the width. Without any, nothing needs new styling.
        if pictureWidth != textWidth {
            pictureWidth = textWidth
            if model.analysis.spans.contains(where: { $0.type == EDDA_IMAGE }) { restyle() }
        }
    }

    // MARK: Revealing

    override func setSelectedRanges(
        _ ranges: [NSValue], affinity: NSSelectionAffinity, stillSelecting: Bool
    ) {
        super.setSelectedRanges(ranges, affinity: affinity, stillSelecting: stillSelecting)
        // While dragging, lines that change their height would move away from the pointer.
        if !stillSelecting, !isTrackingMouse { updateRevealed() }
    }

    private func updateRevealed() {
        guard live != nil else { return }
        let old = model.revealed
        let selection = selectedRanges.map(\.rangeValue).reduce(selectedRange(), NSUnionRange)
        let new = model.lines(touching: selection, in: source)
        guard new != old else { return }
        model.revealed = new
        for range in [old, new] {
            guard let range = range.intersection(NSRange(location: 0, length: source.length)), range.length > 0 else { continue }
            live.refresh(range)
        }
        needsDisplay = true
    }

    // MARK: Mouse

    override func mouseDown(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        if event.modifierFlags.contains(.command), let link = link(at: point) {
            onFollow(link)
        } else if let task = task(at: point) {
            toggle(task)
        } else if event.clickCount == 1, event.modifierFlags.isDisjoint(with: [.shift]), let cell = cell(at: point) {
            window?.makeFirstResponder(self)
            setSelectedRange(cell)
            scrollRangeToVisible(cell)
        } else {
            isTrackingMouse = true
            super.mouseDown(with: event)
            isTrackingMouse = false
            updateRevealed()
        }
    }

    /// A point in the view, in the coordinates of the laid out text.
    private func inside(_ point: NSPoint) -> NSPoint {
        NSPoint(x: point.x - textContainerOrigin.x, y: point.y - textContainerOrigin.y)
    }

    /// The drawn table at a point, which of its lines that is, and the point relative to that line of the grid.
    private func table(at point: NSPoint) -> (table: Table, line: Int, place: NSPoint)? {
        guard let textContainer, live.numberOfGlyphs > 0 else { return nil }
        let point = inside(point)
        let glyph = live.glyphIndex(for: point, in: textContainer)
        let fragment = live.lineFragmentRect(forGlyphAt: glyph, effectiveRange: nil)
        guard fragment.contains(point),
              let (table, line) = model.table(at: live.characterIndexForGlyph(at: glyph)) else { return nil }
        let left = textContainer.lineFragmentPadding + table.indent
        return (table, line, NSPoint(x: point.x - left, y: point.y - fragment.minY))
    }

    func link(at point: NSPoint) -> Link? {
        let destination: String?
        if let (table, line, place) = table(at: point) {
            destination = Table.row(ofLine: line).flatMap { live.layout(of: table).link(at: place, row: $0) }
        } else {
            destination = character(at: point)
                .flatMap { model.span(at: $0, kinds: [EDDA_LINK]) }
                .map(model.analysis.destination)
        }
        return destination.flatMap { Link($0, from: pictures.folder) }
    }

    func task(at point: NSPoint) -> EddaSpan? {
        guard let index = character(at: point),
              let item = model.concealed(in: NSRange(location: index, length: 1)).first(where: { _ in true }),
              case .checkbox = item.look else { return nil }
        return model.span(of: EDDA_TASK, overlapping: item.range)
    }

    private func character(at point: NSPoint) -> Int? {
        textContainer.flatMap { live.character(at: inside(point), in: $0) }
    }

    /// Changes only the character between the brackets.
    func toggle(_ task: EddaSpan) {
        let mark = NSRange(location: Int(task.start) + 1, length: 1)
        let selection = selectedRange()
        perform(Edit(range: mark, text: task.a == 1 ? " " : "x", selection: selection))
    }

    /// Where the caret goes after a click in a table that shows as a grid.
    func cell(at point: NSPoint) -> NSRange? {
        guard let (table, line, place) = table(at: point) else { return nil }
        let number = (Table.row(ofLine: line) ?? 0) * table.columns + live.layout(of: table).column(at: place.x)
        return NSRange(location: Int(model.analysis.spans[table.cells[number]].end), length: 0)
    }

    // MARK: Editing

    /// Applies an edit like typing does, so it can be undone.
    func perform(_ edit: Edit) {
        guard shouldChangeText(in: edit.range, replacementString: edit.text) else { return }
        textStorage?.replaceCharacters(in: edit.range, with: edit.text)
        didChangeText()
        setSelectedRange(edit.selection)
    }

    override func didChangeText() {
        super.didChangeText()
        onEdit()
    }

    /// Accepts what an input method shows so far as text.
    func finishComposing() {
        guard hasMarkedText() else { return }
        inputContext?.discardMarkedText()
        unmarkText()
    }

    override func insertText(_ string: Any, replacementRange: NSRange) {
        let text = (string as? NSAttributedString)?.string ?? string as? String
        super.insertText(text.map { Edits.fit($0, into: source) } ?? string, replacementRange: replacementRange)
    }

    /// Text that is pasted, dropped or sent by a service.
    override func readSelection(from pasteboard: NSPasteboard, type: NSPasteboard.PasteboardType) -> Bool {
        guard type == .string, let text = pasteboard.string(forType: type) else {
            return super.readSelection(from: pasteboard, type: type)
        }
        perform(Edits.insert(Edits.fit(text, into: source), over: rangeForUserTextChange))
        return true
    }

    override var readablePasteboardTypes: [NSPasteboard.PasteboardType] { [.string] }

    override func insertNewline(_ sender: Any?) {
        guard selectedRanges.count == 1 else { return super.insertNewline(sender) }
        let selection = selectedRange()
        let inCode = model.span(at: selection.location, kinds: [EDDA_CODE_BLOCK, EDDA_FRONTMATTER]) != nil
        let edit = (inCode ? nil : Edits.newLine(in: source, at: selection))
            ?? Edits.insert(Edits.lineBreak(in: source), over: selection)
        perform(edit)
        scrollRangeToVisible(selectedRange())
    }

    override func insertTab(_ sender: Any?) {
        guard selectedRanges.count == 1 else { return NSSound.beep() }
        guard let edit = Edits.indent(in: source, selectedRange(), outward: false) else { return super.insertTab(sender) }
        perform(edit)
    }

    override func insertBacktab(_ sender: Any?) {
        guard selectedRanges.count == 1 else { return NSSound.beep() }
        if let edit = Edits.indent(in: source, selectedRange(), outward: true) { perform(edit) }
    }

    @objc func toggleBold(_ sender: Any?) { format { Edits.toggle("**", in: $0, around: $1) } }
    @objc func toggleItalic(_ sender: Any?) { format { Edits.toggle("*", in: $0, around: $1) } }
    @objc func insertLink(_ sender: Any?) { format(Edits.link) }

    private func format(_ edit: (NSString, NSRange) -> Edit) {
        // With several selections it would be unclear where the caret goes, and marks could overlap.
        guard selectedRanges.count == 1 else { return NSSound.beep() }
        perform(edit(source, selectedRange()))
    }
}
