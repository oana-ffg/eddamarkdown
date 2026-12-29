import AppKit

/// Edits the settings. Every change applies at once.
final class SettingsWindow: NSWindowController, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate {
    private static let rowType = NSPasteboard.PasteboardType("com.firefungames.eddamarkdown.folder")
    private let settings: SettingsStore
    private let updates: Updates
    private let addFolder: () -> Void
    private let table = NSTableView()
    private let automatic = NSButton(checkboxWithTitle: "Install updates automatically", target: nil, action: nil)
    private let buttons = NSSegmentedControl(
        images: [NSImage(named: NSImage.addTemplateName)!, NSImage(named: NSImage.removeTemplateName)!],
        trackingMode: .momentary, target: nil, action: nil)

    init(settings: SettingsStore, updates: Updates, addFolder: @escaping () -> Void) {
        self.settings = settings
        self.updates = updates
        self.addFolder = addFolder
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 520, height: 440), styleMask: [.titled, .closable],
            backing: .buffered, defer: true)
        super.init(window: window)
        window.title = "Settings"
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.contentView = makeContent()
        window.center()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    private func makeContent() -> NSView {
        table.addTableColumn(NSTableColumn())
        table.headerView = nil
        table.dataSource = self
        table.delegate = self
        table.registerForDraggedTypes([Self.rowType])
        table.setAccessibilityLabel("Project folders")
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        scroll.borderType = .bezelBorder
        scroll.heightAnchor.constraint(equalToConstant: 150).isActive = true
        scroll.widthAnchor.constraint(equalToConstant: 480).isActive = true
        buttons.target = self
        buttons.action = #selector(pressed)

        let theme = NSPopUpButton()
        theme.addItems(withTitles: Appearance.allCases.map { $0.rawValue.capitalized })
        theme.selectItem(at: Appearance.allCases.firstIndex(of: settings.values.theme)!)
        theme.target = self
        theme.action = #selector(themeChanged)
        let size = NSPopUpButton()
        size.addItems(withTitles: (9...40).map(String.init))
        size.selectItem(withTitle: String(Int(settings.values.fontSize)))
        size.target = self
        size.action = #selector(sizeChanged)
        let reopen = NSButton(checkboxWithTitle: "Reopen the last note at startup", target: self, action: #selector(reopenChanged))
        reopen.state = settings.values.reopenLast ? .on : .off

        automatic.target = self
        automatic.action = #selector(automaticChanged)
        let check = NSButton(title: "Check for Updates…", target: self, action: #selector(checkForUpdates))
        let report = NSButton(title: "Report Issue…", target: nil, action: #selector(AppDelegate.showReport))
        let version = NSTextField(labelWithString: "EddaMarkdown \(IssueReporter.version)")

        let options = NSGridView(views: [
            [NSTextField(labelWithString: "Appearance:"), theme],
            [NSTextField(labelWithString: "Text size:"), size],
            [NSGridCell.emptyContentView, reopen],
            [NSGridCell.emptyContentView, automatic],
        ])
        options.column(at: 0).xPlacement = .trailing
        options.rowAlignment = .firstBaseline
        let stack = NSStackView(views: [
            NSTextField(labelWithString: "Folders to open at startup (drag to reorder):"), scroll, buttons, options,
            version, NSStackView(views: [check, report]),
        ])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.edgeInsets = NSEdgeInsets(top: 20, left: 20, bottom: 20, right: 20)
        stack.setCustomSpacing(20, after: buttons)
        stack.setCustomSpacing(20, after: options)
        return stack
    }

    /// Sparkle's window and the main window change settings, too.
    func windowDidBecomeKey(_ notification: Notification) { refresh() }

    func refresh() {
        table.reloadData()
        automatic.state = updates.isAutomatic ? .on : .off
    }

    @objc private func pressed() {
        if buttons.selectedSegment == 0 {
            addFolder()
        } else if settings.values.folders.indices.contains(table.selectedRow) {
            settings.update { $0.folders.remove(at: table.selectedRow) }
        }
        refresh()
    }

    @objc private func themeChanged(_ sender: NSPopUpButton) {
        settings.update { $0.theme = Appearance.allCases[sender.indexOfSelectedItem] }
    }

    @objc private func sizeChanged(_ sender: NSPopUpButton) {
        settings.update { $0.fontSize = Double(9 + sender.indexOfSelectedItem) }
    }

    @objc private func reopenChanged(_ sender: NSButton) {
        settings.update { $0.reopenLast = sender.state == .on }
    }

    @objc private func automaticChanged() { updates.isAutomatic = automatic.state == .on }

    @objc private func checkForUpdates() { updates.check() }

    func numberOfRows(in tableView: NSTableView) -> Int { settings.values.folders.count }

    func tableView(_ tableView: NSTableView, viewFor column: NSTableColumn?, row: Int) -> NSView? {
        let label = NSTextField(labelWithString: (settings.values.folders[row] as NSString).abbreviatingWithTildeInPath)
        label.lineBreakMode = .byTruncatingMiddle
        return label
    }

    func tableView(_ tableView: NSTableView, pasteboardWriterForRow row: Int) -> NSPasteboardWriting? {
        let item = NSPasteboardItem()
        item.setString(String(row), forType: Self.rowType)
        return item
    }

    func tableView(
        _ tableView: NSTableView, validateDrop info: NSDraggingInfo, proposedRow row: Int,
        proposedDropOperation operation: NSTableView.DropOperation
    ) -> NSDragOperation { operation == .above ? .move : [] }

    func tableView(
        _ tableView: NSTableView, acceptDrop info: NSDraggingInfo, row: Int, dropOperation: NSTableView.DropOperation
    ) -> Bool {
        guard let from = info.draggingPasteboard.string(forType: Self.rowType).flatMap(Int.init) else { return false }
        settings.update { $0.folders.move(from: from, before: row) }
        refresh()
        return true
    }
}

extension Array {
    /// Moves one element to before the one now at `target`.
    mutating func move(from source: Int, before target: Int) {
        let element = remove(at: source)
        insert(element, at: target > source ? target - 1 : target)
    }
}
