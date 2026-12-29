import AppKit

/// The project folders and their documents.
final class Sidebar: NSViewController, NSOutlineViewDataSource, NSOutlineViewDelegate, NSMenuDelegate {
    private let outline = NSOutlineView()
    private var roots: [FolderNode] = []
    private lazy var watcher = FolderWatcher { [weak self] in self?.changed($0) }
    private var isSelecting = false
    /// Asks to open a document. Returns whether it is open now.
    var onOpen: (URL) -> Bool = { _ in false }
    var onRemoveFolder: (URL) -> Void = { _ in }
    var onMoved: (_ from: URL, _ to: URL) -> Void = { _, _ in }
    /// Asks whether a file or folder may go away.
    var onWillDelete: (URL) -> Bool = { _ in true }
    var onDeleted: (URL) -> Void = { _ in }
    var onFailure: (String) -> Void = { _ in }
    var onDiskChange: () -> Void = {}
    /// The open document. The sidebar keeps it selected.
    var current: URL? { didSet { selectCurrent(); watch() } }

    override func loadView() {
        let column = NSTableColumn()
        outline.addTableColumn(column)
        outline.outlineTableColumn = column
        outline.headerView = nil
        outline.style = .sourceList
        outline.rowSizeStyle = .default
        outline.autosaveExpandedItems = false
        outline.dataSource = self
        outline.delegate = self
        outline.target = self
        outline.doubleAction = #selector(toggleFolder)
        let menu = NSMenu()
        menu.delegate = self
        outline.menu = menu
        outline.setAccessibilityLabel("Project folders")
        let scroll = NSScrollView()
        scroll.documentView = outline
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = false
        view = scroll
    }

    func show(_ folders: [URL]) {
        _ = view
        let known = Dictionary(roots.map { ($0.url, $0) }, uniquingKeysWith: { first, _ in first })
        roots = folders.map { known[$0] ?? FolderNode($0, isFolder: true) }
        outline.reloadData()
        for root in roots where root.isAvailable { outline.expandItem(root) }
        selectCurrent()
        watch()
    }

    private func watch() {
        // The open document can be outside the project folders.
        let folder = current.map { [$0.deletingLastPathComponent().path] } ?? []
        if !watcher.watch(Set(roots.map(\.url.path) + folder)) {
            onFailure("Changes that other programs make in these folders will not show up by themselves, because macOS refused to report them.")
        }
    }

    private func changed(_ folders: FolderWatcher.Changes) {
        for root in roots { refresh(root, folders) }
        selectCurrent()
        onDiskChange()
    }

    private func refresh(_ node: FolderNode, _ folders: FolderWatcher.Changes) {
        if roots.contains(where: { $0 === node }) { outline.reloadItem(node) }
        guard node.children != nil else { return }
        if folders.contain(node.url.path) { reload(node) }
        for child in node.children ?? [] where child.isFolder { refresh(child, folders) }
    }

    private func reload(_ node: FolderNode) {
        do {
            try node.load()
        } catch {
            // If the folder is gone, its parent's change removes it, and a project folder shows as unavailable.
            if (error as? CocoaError)?.code != .fileReadNoSuchFile {
                onFailure("“\(node.name)” could not be read. \(error.localizedDescription)")
            }
            node.unload()
            outline.collapseItem(node)
        }
        outline.reloadItem(node, reloadChildren: true)
    }

    // MARK: Data

    private func children(_ item: Any?) -> [FolderNode] {
        item == nil ? roots : (item as? FolderNode)?.children ?? []
    }

    func outlineView(_ view: NSOutlineView, numberOfChildrenOfItem item: Any?) -> Int { children(item).count }
    func outlineView(_ view: NSOutlineView, child index: Int, ofItem item: Any?) -> Any { children(item)[index] }
    func outlineView(_ view: NSOutlineView, isItemExpandable item: Any) -> Bool {
        (item as? FolderNode)?.isFolder == true
    }

    func outlineViewItemWillExpand(_ notification: Notification) {
        guard let node = notification.userInfo?["NSObject"] as? FolderNode else { return }
        do {
            try node.load()
        } catch {
            NSAlert(error: error).runModal()
        }
    }

    func outlineViewItemDidCollapse(_ notification: Notification) {
        (notification.userInfo?["NSObject"] as? FolderNode)?.unload()
    }

    func outlineView(_ view: NSOutlineView, viewFor column: NSTableColumn?, item: Any) -> NSView? {
        guard let node = item as? FolderNode else { return nil }
        let identifier = NSUserInterfaceItemIdentifier("row")
        let row = view.makeView(withIdentifier: identifier, owner: nil) as? NSTableCellView ?? makeRow(identifier)
        let isAvailable = !roots.contains { $0 === node } || node.isAvailable
        row.textField?.stringValue = isAvailable ? node.name : "\(node.name) (unavailable)"
        row.textField?.textColor = isAvailable ? .labelColor : .tertiaryLabelColor
        row.imageView?.image = NSImage(systemSymbolName: node.isFolder ? "folder" : "doc.text", accessibilityDescription: nil)
        row.toolTip = node.url.path
        return row
    }

    private func makeRow(_ identifier: NSUserInterfaceItemIdentifier) -> NSTableCellView {
        let row = NSTableCellView()
        row.identifier = identifier
        let (image, text) = (NSImageView(), NSTextField(labelWithString: ""))
        text.lineBreakMode = .byTruncatingMiddle
        for view in [image, text] {
            view.translatesAutoresizingMaskIntoConstraints = false
            row.addSubview(view)
        }
        row.imageView = image
        row.textField = text
        NSLayoutConstraint.activate([
            image.leadingAnchor.constraint(equalTo: row.leadingAnchor, constant: 2),
            image.centerYAnchor.constraint(equalTo: row.centerYAnchor),
            image.widthAnchor.constraint(equalToConstant: 18),
            text.leadingAnchor.constraint(equalTo: image.trailingAnchor, constant: 5),
            text.trailingAnchor.constraint(equalTo: row.trailingAnchor),
            text.centerYAnchor.constraint(equalTo: row.centerYAnchor),
        ])
        return row
    }

    // MARK: Selection

    func outlineViewSelectionDidChange(_ notification: Notification) {
        guard !isSelecting, let node = outline.item(atRow: outline.selectedRow) as? FolderNode,
              !node.isFolder, node.url != current else { return }
        if !onOpen(node.url) { selectCurrent() }
    }

    private func selectCurrent() {
        guard isViewLoaded else { return }
        isSelecting = true
        defer { isSelecting = false }
        let row = (0..<outline.numberOfRows).first { (outline.item(atRow: $0) as? FolderNode)?.url == current }
        if let row {
            outline.selectRowIndexes([row], byExtendingSelection: false)
        } else if (outline.item(atRow: outline.selectedRow) as? FolderNode)?.isFolder != true {
            outline.deselectAll(nil)
        }
    }

    @objc private func toggleFolder() {
        guard let node = outline.item(atRow: outline.clickedRow) as? FolderNode, node.isFolder else { return }
        outline.isItemExpanded(node) ? outline.collapseItem(node) : outline.expandItem(node)
    }

    // MARK: Menu

    /// The row a menu command is about: the clicked one, or else the selected one.
    private var target: FolderNode? {
        outline.item(atRow: outline.clickedRow >= 0 ? outline.clickedRow : outline.selectedRow) as? FolderNode
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        guard let node = target else { return }
        func add(_ title: String, _ action: Selector) {
            menu.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
        }
        let isRoot = roots.contains { $0 === node }
        if !isRoot || node.isAvailable {
            add("New Note", #selector(newNote))
            add("Show in Finder", #selector(reveal))
        }
        if isRoot {
            add("Remove from Sidebar", #selector(removeFolder))
        } else {
            add("Rename…", #selector(rename))
            add("Move to Trash…", #selector(moveToTrash))
        }
    }

    /// Creates an empty note in the selected folder and opens it.
    @objc func newNote() {
        let place = target.map { $0.isFolder ? $0.url : $0.url.deletingLastPathComponent() }
        guard let folder = place ?? current?.deletingLastPathComponent() ?? roots.first(where: \.isAvailable)?.url else {
            return NSSound.beep()
        }
        let url = folder.appending(path: "Untitled.md").available().standardizedFileURL
        attempt {
            _ = try FileContent.write("", to: url, replacing: nil)
            update(folder)
            _ = onOpen(url)
        }
    }

    @objc private func rename() {
        guard let node = target, let name = askForName(node), name != node.name else { return }
        let url = node.url.deletingLastPathComponent().appending(path: name).standardizedFileURL
        attempt {
            try FileManager.default.moveItem(at: node.url, to: url)
            onMoved(node.url, url)
            update(url.deletingLastPathComponent())
        }
    }

    private func askForName(_ node: FolderNode) -> String? {
        let alert = NSAlert()
        alert.messageText = "Rename “\(node.name)”"
        alert.addButton(withTitle: "Rename")
        alert.addButton(withTitle: "Cancel")
        let field = NSTextField(string: node.name)
        field.frame = NSRect(x: 0, y: 0, width: 280, height: 24)
        alert.accessoryView = field
        alert.window.initialFirstResponder = field
        guard alert.runModal() == .alertFirstButtonReturn else { return nil }
        let name = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        return name.isEmpty || name.contains("/") ? nil : name
    }

    @objc private func moveToTrash() {
        guard let node = target else { return }
        let alert = NSAlert()
        alert.messageText = "Move “\(node.name)” to the Trash?"
        if node.isFolder { alert.informativeText = "This includes everything in the folder, also files not shown here." }
        alert.addButton(withTitle: "Move to Trash")
        alert.addButton(withTitle: "Cancel")
        guard alert.runModal() == .alertFirstButtonReturn, onWillDelete(node.url) else { return }
        attempt {
            try FileManager.default.trashItem(at: node.url, resultingItemURL: nil)
            onDeleted(node.url)
            update(node.url.deletingLastPathComponent())
        }
    }

    @objc private func reveal() {
        if let node = target { NSWorkspace.shared.activateFileViewerSelecting([node.url]) }
    }

    @objc private func removeFolder() {
        if let node = target { onRemoveFolder(node.url) }
    }

    /// Shows a change made here right away, without waiting for the file system to report it.
    private func update(_ folder: URL) {
        for root in roots { refresh(root, .folders([folder.standardizedFileURL.path])) }
        selectCurrent()
    }

    private func attempt(_ action: () throws -> Void) {
        do { try action() } catch { NSAlert(error: error).runModal() }
    }
}
