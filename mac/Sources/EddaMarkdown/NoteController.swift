import AppKit

/// The open document: loading, saving, and noticing changes by other programs.
final class NoteController {
    enum State: Equatable {
        case saved
        case edited
        /// Another program changed the file while there were unsaved edits.
        case conflict
        /// Another program deleted or moved the file.
        case missing
        case failed(String)
    }

    let editor: EditorView
    private(set) var url: URL?
    private(set) var state = State.saved { didSet { if state != oldValue { onStateChange() } } }
    var onStateChange: () -> Void = {}
    private var content = FileContent(text: "")
    private var timer: Timer?
    private static let delay: TimeInterval = 1

    init(editor: EditorView) {
        self.editor = editor
        editor.onEdit = { [weak self] in self?.edited() }
    }

    var hasUnsavedText: Bool { state != .saved }

    /// Shows another document. The caller has made sure that nothing unsaved is lost.
    func open(_ url: URL) throws {
        let content = try FileContent(reading: url)
        show(content, at: url)
    }

    func close() { show(FileContent(text: ""), at: nil) }

    private func show(_ content: FileContent, at url: URL?) {
        timer?.invalidate()
        self.content = content
        self.url = url
        editor.isEditable = url != nil
        editor.load(content.text, folder: url?.deletingLastPathComponent())
        state = .saved
        onStateChange()
    }

    /// Follows a rename made in the app.
    func moved(to url: URL) {
        self.url = url
        editor.pictures.folder = url.deletingLastPathComponent()
        onStateChange()
    }

    private func edited() {
        if state == .saved { state = .edited }
        // The other states wait for a decision by the user, except that a failed save is tried again.
        guard state != .conflict, state != .missing else { return }
        timer?.invalidate()
        timer = .scheduledTimer(withTimeInterval: Self.delay, repeats: false) { [weak self] _ in self?.save() }
    }

    /// Saves unsaved edits. Returns whether everything is safely on disk.
    @discardableResult
    func save() -> Bool {
        timer?.invalidate()
        switch state {
        case .saved: return true
        case .conflict, .missing: return false
        case .edited, .failed: return write()
        }
    }

    private func write() -> Bool {
        guard let url else { return false }
        content.text = editor.string
        do {
            try content.write(to: url)
            state = .saved
            return true
        } catch FileFailure.changed {
            state = .conflict
        } catch {
            state = FileManager.default.fileExists(atPath: url.path) ? .failed(error.localizedDescription) : .missing
        }
        return false
    }

    /// Loads the file again if another program changed it.
    func checkDisk() {
        guard let url else { return }
        guard FileManager.default.fileExists(atPath: url.path) else {
            state = .missing
            return
        }
        do {
            let disk = try FileContent(reading: url)
            if disk.stamp == content.stamp {
                // The file came back unchanged.
                if state == .missing { state = editor.string == content.text ? .saved : .edited }
            } else if state == .saved || editor.string == disk.text {
                take(disk)
            } else {
                timer?.invalidate()
                state = .conflict
            }
        } catch {
            state = .failed(error.localizedDescription)
        }
    }

    private func take(_ disk: FileContent) {
        timer?.invalidate()
        content = disk
        if editor.string != disk.text { editor.merge(disk.text) }
        state = .saved
    }

    // MARK: Decisions by the user

    /// Replaces the version on disk, or creates the file again if it is gone.
    func keepMine() {
        guard let url else { return }
        do {
            content.stamp = FileManager.default.fileExists(atPath: url.path) ? try FileContent(reading: url).stamp : nil
            _ = write()
        } catch {
            state = .failed(error.localizedDescription)
        }
    }

    func loadTheirs() {
        guard let url else { return }
        do {
            take(try FileContent(reading: url))
        } catch {
            state = .failed(error.localizedDescription)
        }
    }

    /// Saves the text in the window under a new name next to the original, and opens that.
    func saveCopy() {
        guard let url else { return }
        var copy = FileContent(text: editor.string)
        copy.bom = content.bom
        let target = url.available(suffix: " (my version)")
        do {
            try copy.write(to: target)
            content = copy
            self.url = target
            state = .saved
            onStateChange()
        } catch {
            state = .failed(error.localizedDescription)
        }
    }
}

extension URL {
    /// This location with a suffix on the name, and a number if that exists already.
    func available(suffix: String = "") -> URL {
        let folder = deletingLastPathComponent()
        let name = deletingPathExtension().lastPathComponent + suffix
        var number = 1
        while true {
            let candidate = folder.appending(path: name + (number == 1 ? "" : " \(number)")).appendingPathExtension(pathExtension)
            if !FileManager.default.fileExists(atPath: candidate.path) { return candidate }
            number += 1
        }
    }
}
