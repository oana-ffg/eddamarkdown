import AppKit

/// Finds documents by name across all project folders. The file list exists only while the panel is open.
final class QuickOpen: NSObject, NSSearchFieldDelegate, NSTableViewDataSource, NSTableViewDelegate, NSWindowDelegate {
    struct Entry {
        var url: URL
        /// The path below the project folder, starting with that folder's name.
        var path: String
    }

    private static let shownResults = 100
    private let onOpen: (URL) -> Void
    private let onFailure: (String) -> Void
    private var panel: NSPanel?
    private let field = NSSearchField()
    private let table = NSTableView()
    private var entries: [Entry] = []
    private var results: [Entry] = []
    private var scan: Task<Void, Never>?

    init(onOpen: @escaping (URL) -> Void, onFailure: @escaping (String) -> Void) {
        self.onOpen = onOpen
        self.onFailure = onFailure
    }

    func show(over window: NSWindow, folders: [URL]) {
        close()
        let panel = makePanel()
        self.panel = panel
        panel.setFrameOrigin(NSPoint(x: window.frame.midX - panel.frame.width / 2, y: window.frame.maxY - panel.frame.height - 90))
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(field)
        scan = Task.detached(priority: .userInitiated) { [weak self] in
            let (found, unreadable) = Self.find(in: folders)
            await self?.show(found, unreadable)
        }
    }

    @MainActor private func show(_ found: [Entry], _ unreadable: [String]) {
        guard !Task.isCancelled else { return }
        entries = found
        filter()
        if !unreadable.isEmpty {
            onFailure("Notes in these folders are missing from the search, because they could not be read: \(unreadable.formatted())")
        }
    }

    private func makePanel() -> NSPanel {
        let panel = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: 560, height: 360),
            styleMask: [.titled, .fullSizeContentView, .utilityWindow], backing: .buffered, defer: true)
        panel.titleVisibility = .hidden
        panel.titlebarAppearsTransparent = true
        panel.isReleasedWhenClosed = false
        panel.delegate = self
        field.stringValue = ""
        field.placeholderString = "Find a note by name"
        field.font = .systemFont(ofSize: 16)
        field.delegate = self
        if table.tableColumns.isEmpty { table.addTableColumn(NSTableColumn()) }
        table.headerView = nil
        table.rowHeight = 24
        table.dataSource = self
        table.delegate = self
        table.target = self
        table.doubleAction = #selector(openSelected)
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        let stack = NSStackView(views: [field, scroll])
        stack.orientation = .vertical
        stack.edgeInsets = NSEdgeInsets(top: 14, left: 14, bottom: 14, right: 14)
        panel.contentView = stack
        return panel
    }

    private func close() {
        scan?.cancel()
        entries = []
        results = []
        table.reloadData()
        let closing = panel
        panel = nil
        closing?.close()
    }

    func windowDidResignKey(_ notification: Notification) { close() }

    /// Stops early when its task is cancelled.
    nonisolated static func find(in folders: [URL]) -> (entries: [Entry], unreadable: [String]) {
        var found: [Entry] = []
        var unreadable: [String] = []
        for folder in folders {
            let start = folder.deletingLastPathComponent().path.count + 1
            var open = [folder]
            while !Task.isCancelled, let next = open.popLast() {
                do {
                    for entry in try FolderNode.contents(of: next) {
                        if entry.isFolder { open.append(entry.url) } else {
                            found.append(Entry(url: entry.url, path: String(entry.url.path.dropFirst(start))))
                        }
                    }
                } catch {
                    unreadable.append(next.path)
                }
            }
        }
        return (found, unreadable)
    }

    /// Every word has to occur in the path. Matches in the file name come first, then short paths.
    static func filter(_ entries: [Entry], by query: String) -> [Entry] {
        let words = query.split(separator: " ").map(String.init)
        return entries
            .filter { entry in words.allSatisfy(entry.path.containsLoosely) }
            .map { (entry: $0, byName: words.allSatisfy($0.url.lastPathComponent.containsLoosely)) }
            .sorted { $0.byName != $1.byName ? $0.byName : $0.entry.path.count < $1.entry.path.count }
            .map(\.entry)
    }

    private func filter() {
        results = Array(Self.filter(entries, by: field.stringValue).prefix(Self.shownResults))
        table.reloadData()
        if !results.isEmpty { table.selectRowIndexes([0], byExtendingSelection: false) }
    }

    func controlTextDidChange(_ notification: Notification) { filter() }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy command: Selector) -> Bool {
        switch command {
        case #selector(NSResponder.moveDown): move(1)
        case #selector(NSResponder.moveUp): move(-1)
        case #selector(NSResponder.insertNewline): openSelected()
        case #selector(NSResponder.cancelOperation): close()
        default: return false
        }
        return true
    }

    private func move(_ step: Int) {
        guard !results.isEmpty else { return }
        let row = min(results.count - 1, max(0, table.selectedRow + step))
        table.selectRowIndexes([row], byExtendingSelection: false)
        table.scrollRowToVisible(row)
    }

    @objc private func openSelected() {
        guard results.indices.contains(table.selectedRow) else { return }
        let url = results[table.selectedRow].url
        close()
        onOpen(url)
    }

    func numberOfRows(in tableView: NSTableView) -> Int { results.count }

    func tableView(_ tableView: NSTableView, viewFor column: NSTableColumn?, row: Int) -> NSView? {
        let label = NSTextField(labelWithString: results[row].path)
        label.lineBreakMode = .byTruncatingHead
        return label
    }
}

private extension String {
    func containsLoosely(_ word: String) -> Bool {
        range(of: word, options: [.caseInsensitive, .diacriticInsensitive]) != nil
    }
}
