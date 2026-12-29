import AppKit

/// The window with the sidebar and the open document.
final class MainWindow: NSWindowController, NSWindowDelegate {
    private let settings: SettingsStore
    private let sidebar = Sidebar()
    private let editor = EditorView.make()
    private let note: NoteController
    private let noteBanner = Banner()
    private let appBanner = Banner()
    private var warnings: [String] = []
    private let welcome = NSStackView()
    private lazy var quickOpen = QuickOpen(
        onOpen: { [weak self] in _ = self?.open($0) }, onFailure: { [weak self] in self?.warn($0) })

    init(settings: SettingsStore) {
        self.settings = settings
        note = NoteController(editor: editor)
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1080, height: 720),
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered, defer: true)
        super.init(window: window)
        window.isReleasedWhenClosed = false
        window.tabbingMode = .disallowed
        window.minSize = NSSize(width: 480, height: 300)
        window.delegate = self
        window.contentViewController = makeContent()
        window.setContentSize(NSSize(width: 1080, height: 720))
        window.center()
        window.setFrameAutosaveName("main")
        let toolbar = NSToolbar(identifier: "main")
        toolbar.delegate = self
        toolbar.displayMode = .iconOnly
        window.toolbar = toolbar
        window.toolbarStyle = .unifiedCompact
        connect()
        applySettings()
        if let problem = settings.problem { warn(problem) }
        reopen()
        noteChanged()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    private func makeContent() -> NSViewController {
        let scroll = NSScrollView()
        scroll.documentView = editor
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = true
        scroll.backgroundColor = .textBackgroundColor

        welcome.orientation = .vertical
        welcome.spacing = 12
        let content = NSViewController()
        let stack = NSStackView(views: [appBanner, noteBanner, welcome, scroll])
        stack.orientation = .vertical
        stack.spacing = 0
        stack.detachesHiddenViews = true
        content.view = NSView()
        stack.translatesAutoresizingMaskIntoConstraints = false
        content.view.addSubview(stack)
        let safe = content.view.safeAreaLayoutGuide
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: safe.leadingAnchor), stack.trailingAnchor.constraint(equalTo: safe.trailingAnchor),
            stack.topAnchor.constraint(equalTo: safe.topAnchor), stack.bottomAnchor.constraint(equalTo: safe.bottomAnchor),
            appBanner.widthAnchor.constraint(equalTo: stack.widthAnchor), noteBanner.widthAnchor.constraint(equalTo: stack.widthAnchor),
            scroll.widthAnchor.constraint(equalTo: stack.widthAnchor),
        ])

        let split = NSSplitViewController()
        let side = NSSplitViewItem(sidebarWithViewController: sidebar)
        side.minimumThickness = 180
        side.preferredThicknessFraction = 0.24
        side.maximumThickness = 480
        split.addSplitViewItem(side)
        split.addSplitViewItem(NSSplitViewItem(viewController: content))
        split.splitView.autosaveName = "main"
        return split
    }

    private func connect() {
        note.onStatusChange = { [weak self] in self?.noteChanged() }
        note.onRescue = { [weak self] in self?.reportRescue($0) }
        note.onMove = { [weak self] in self?.noteMoved() }
        editor.onFollow = { [weak self] in self?.follow($0) }
        settings.onChange = { [weak self] in self?.settingsChanged(from: $0) }
        settings.onFailure = { [weak self] in self?.warn($0) }
        sidebar.onOpen = { [weak self] in self?.open($0) ?? false }
        sidebar.onDiskChange = { [weak self] in self?.note.checkDisk() }
        sidebar.onRemoveFolder = { [weak self] folder in
            self?.settings.update { $0.folders.removeAll { URL(filePath: $0).standardizedFileURL == folder } }
        }
        sidebar.onMoved = { [weak self] in self?.moved(from: $0, to: $1) }
        sidebar.onWillDelete = { [weak self] in self?.mayDelete($0) ?? true }
        sidebar.onDeleted = { [weak self] in self?.deleted($0) }
        sidebar.onFailure = { [weak self] in self?.warn($0) }
    }

    // MARK: Settings

    private var folders: [URL] {
        settings.values.folders.map { URL(filePath: $0, directoryHint: .isDirectory).standardizedFileURL }
    }

    private func applySettings() {
        NSApp.appearance = settings.values.theme.appearance
        editor.theme = Theme(size: settings.values.fontSize)
        editor.projects = folders
        sidebar.show(folders)
    }

    private func settingsChanged(from old: Settings) {
        var (before, after) = (old, settings.values)
        before.lastFile = nil
        after.lastFile = nil
        if before != after {
            applySettings()
            noteChanged()
        }
    }

    private func reopen() {
        guard settings.values.reopenLast, let path = settings.values.lastFile,
              FileManager.default.fileExists(atPath: path) else { return }
        open(URL(filePath: path))
    }

    func addFolder(_ url: URL) {
        let path = url.standardizedFileURL.path
        settings.update { if !$0.folders.contains(path) { $0.folders.append(path) } }
    }

    @objc func chooseFolder(_ sender: Any?) {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = true
        panel.prompt = "Add"
        panel.message = "Choose folders to show in the sidebar every time the app starts."
        if panel.runModal() == .OK { panel.urls.forEach(addFolder) }
    }

    // MARK: Documents

    /// Opens a document unless the current one has text that could not be saved.
    @discardableResult
    func open(_ url: URL) -> Bool {
        let url = url.standardizedFileURL
        guard url != note.url else { return true }
        guard leaveNote() else { return false }
        do {
            try note.open(url)
        } catch {
            let alert = NSAlert()
            alert.messageText = "“\(url.lastPathComponent)” could not be opened"
            alert.informativeText = error.localizedDescription
            alert.runModal()
            return false
        }
        window?.makeFirstResponder(editor)
        return true
    }

    /// Returns whether the current document can go away without losing text. `canCopy` is false
    /// when a copy next to it would go away too.
    func leaveNote(canCopy: Bool = true) -> Bool {
        if note.save() { return true }
        let alert = NSAlert()
        alert.alertStyle = .critical
        alert.messageText = "“\(note.url?.lastPathComponent ?? "")” has changes that are not saved"
        alert.informativeText = problem ?? ""
        alert.addButton(withTitle: "Go Back")
        let copy = canCopy ? alert.addButton(withTitle: "Save as a Copy") : nil
        let discard = alert.addButton(withTitle: "Discard Changes")
        discard.hasDestructiveAction = true
        let choice = alert.runModal().rawValue
        if choice == copy?.tag {
            return note.saveCopy()
        }
        return choice == discard.tag
    }

    private func moved(from old: URL, to new: URL) {
        if let moved = note.url?.replacing(old, with: new) { note.moved(to: moved) }
    }

    private func isOpen(in place: URL) -> Bool { note.url?.replacing(place, with: place) != nil }

    private func mayDelete(_ place: URL) -> Bool {
        !isOpen(in: place) || leaveNote(canCopy: place == note.url)
    }

    private func deleted(_ place: URL) {
        if isOpen(in: place) { note.close() }
    }

    private func follow(_ link: Link) {
        switch link {
        case .web(let url):
            NSWorkspace.shared.open(url)
        case .file(let url) where !FileManager.default.fileExists(atPath: url.path):
            NSSound.beep()
        case .file(let url) where FolderNode.documentTypes.contains(url.pathExtension.lowercased()):
            open(url)
        case .file(let url):
            // Never launched: a note could link to anything.
            NSWorkspace.shared.activateFileViewerSelecting([url])
        }
    }

    @objc func saveDocument(_ sender: Any?) { note.save() }
    @objc func newDocument(_ sender: Any?) { sidebar.newNote() }
    @objc func showQuickOpen(_ sender: Any?) {
        if let window { quickOpen.show(over: window, folders: folders) }
    }
    @objc func biggerText(_ sender: Any?) { settings.update { $0.fontSize = min(40, $0.fontSize + 1) } }
    @objc func smallerText(_ sender: Any?) { settings.update { $0.fontSize = max(9, $0.fontSize - 1) } }

    // MARK: Status

    /// What is wrong with the document, for the user.
    private var problem: String? {
        let question: String? = switch note.status.question {
        case nil: nil
        case .conflict(_, isRenewed: true): "Another program changed this file again in the meantime, so nothing happened yet. Your version is not saved."
        case .conflict: "Another program changed this file while you were editing it. Your version is not saved."
        case .missing: "This file was moved or deleted by another program. The text here is the last version."
        }
        let failure = note.status.failure.map {
            question != nil ? "That did not work. \($0)" : "This file could not be \(note.status.isEdited ? "saved" : "read"). \($0)"
        }
        let parts = [question, failure].compactMap { $0 }
        return parts.isEmpty ? nil : parts.joined(separator: " ")
    }

    private func noteMoved() {
        sidebar.current = note.url
        settings.update { $0.lastFile = note.url?.path }
        noteChanged()
    }

    private func noteChanged() {
        let url = note.url
        window?.title = url?.deletingPathExtension().lastPathComponent ?? "EddaMarkdown"
        window?.subtitle = url?.deletingLastPathComponent().lastPathComponent ?? ""
        window?.representedURL = url
        window?.isDocumentEdited = note.hasUnsavedText
        editor.enclosingScrollView?.isHidden = url == nil
        showWelcome(url == nil)
        guard let problem else {
            noteBanner.isHidden = true
            return
        }
        let copy = Banner.Action(title: "Save as a Copy") { [note] in note.saveCopy() }
        switch note.status.question {
        case .conflict:
            noteBanner.show(problem, [
                .init(title: "Keep Mine") { [note] in note.keepMine() },
                .init(title: "Load Theirs") { [note] in note.loadTheirs() },
                copy,
            ])
        case .missing:
            noteBanner.show(problem, [.init(title: "Save It Again") { [note] in note.keepMine() }])
        case nil:
            let retry = Banner.Action(title: "Try Again") { [note] in
                if note.status.isEdited { note.save() } else { note.checkDisk() }
            }
            noteBanner.show(problem, [retry, copy])
        }
    }

    private func showWelcome(_ isVisible: Bool) {
        welcome.isHidden = !isVisible
        guard isVisible else { return }
        let hasFolders = !settings.values.folders.isEmpty
        let label = NSTextField(labelWithString: hasFolders ? "Choose a note, or press ⌘P to find one." : "Add a folder with Markdown files to start.")
        label.textColor = .secondaryLabelColor
        let button = NSButton(title: "Add Folder…", target: self, action: #selector(chooseFolder))
        welcome.setViews(hasFolders ? [label] : [label, button], in: .center)
    }

    /// Shows a message until the user dismisses it.
    private func warn(_ message: String) {
        if !warnings.contains(message) { warnings.append(message) }
        appBanner.show(warnings.joined(separator: "\n"), [.init(title: "Dismiss") { [weak self] in
            self?.warnings = []
            self?.appBanner.isHidden = true
        }])
    }

    /// The app may be about to quit, so a banner alone could go unseen.
    private func reportRescue(_ message: String) {
        warn(message)
        let alert = NSAlert()
        alert.alertStyle = .critical
        alert.messageText = "Two programs saved the same file at once"
        alert.informativeText = message
        alert.runModal()
    }

    func windowDidResignKey(_ notification: Notification) { note.save() }
    func windowDidBecomeKey(_ notification: Notification) { note.checkDisk() }
    func windowShouldClose(_ sender: NSWindow) -> Bool {
        NSApp.terminate(nil)
        return false
    }
}

extension MainWindow: NSToolbarDelegate {
    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [.toggleSidebar, .sidebarTrackingSeparator]
    }

    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        toolbarDefaultItemIdentifiers(toolbar)
    }
}

extension URL {
    /// This location after `old`, which is itself or a folder around it, became `new`.
    func replacing(_ old: URL, with new: URL) -> URL? {
        let (parts, start) = (pathComponents, old.pathComponents)
        guard parts.starts(with: start) else { return nil }
        return parts.dropFirst(start.count).reduce(new) { $0.appending(path: $1) }.standardizedFileURL
    }
}
