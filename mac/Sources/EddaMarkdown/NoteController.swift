import AppKit

/// The open document: loading, saving, and noticing changes by other programs.
final class NoteController {
    enum Problem: Equatable {
        /// Another program changed the file while there were unsaved edits. The stamp is that version's.
        case conflict(UInt64)
        /// Another program deleted or moved the file.
        case missing
        /// The last read or save did not work.
        case failed(String)
    }

    struct Status: Equatable {
        var isEdited = false
        var problem: Problem?
    }

    let editor: EditorView
    private(set) var url: URL? { didSet { if url != oldValue { onMove() } } }
    private(set) var status = Status() { didSet { if status != oldValue { onStatusChange() } } }
    /// Called when another file is open, or the same one at another place.
    var onMove: () -> Void = {}
    var onStatusChange: () -> Void = {}
    /// The version on disk that the text is based on.
    private var bom = false
    private var stamp: UInt64 = 0
    private var timer: Timer?
    private static let delay: TimeInterval = 1

    init(editor: EditorView) {
        self.editor = editor
        editor.onEdit = { [weak self] in self?.edited() }
    }

    /// Whether the text in the window exists nowhere else.
    var hasUnsavedText: Bool { status.isEdited || status.problem == .missing }

    /// Problems that only the user can solve.
    private var needsDecision: Bool {
        switch status.problem {
        case .conflict, .missing: true
        case .failed, nil: false
        }
    }

    /// Shows another document. The caller has made sure that nothing unsaved is lost.
    func open(_ url: URL) throws {
        let content = try FileContent(reading: url)
        show(content.text, at: url)
        accept(content)
    }

    func close() { show("", at: nil) }

    private func show(_ text: String, at url: URL?) {
        timer?.invalidate()
        editor.isEditable = url != nil
        editor.load(text, folder: url?.deletingLastPathComponent())
        status = Status()
        self.url = url
    }

    /// Follows a rename made in the app.
    func moved(to url: URL) {
        editor.pictures.folder = url.deletingLastPathComponent()
        self.url = url
    }

    // MARK: Saving

    private func edited() {
        status.isEdited = true
        if !needsDecision { schedule() }
    }

    private func schedule() {
        timer?.invalidate()
        timer = .scheduledTimer(withTimeInterval: Self.delay, repeats: false) { [weak self] _ in self?.catchUp() }
    }

    /// Does what an edit or a change on disk left to do.
    private func catchUp() {
        // Half-typed characters of an input method are not text yet.
        if editor.hasMarkedText() { return schedule() }
        if status.isEdited, !needsDecision { save() } else { checkDisk() }
    }

    /// Saves unsaved edits. Returns whether the document can go away without losing text.
    @discardableResult
    func save() -> Bool {
        editor.finishComposing()
        timer?.invalidate()
        if status.isEdited, !needsDecision { write(replacing: stamp) }
        return !hasUnsavedText
    }

    private func write(replacing expected: UInt64?) {
        guard let url else { return }
        do {
            stamp = try FileContent.write(editor.text, bom: bom, to: url, replacing: expected)
            status = Status()
        } catch FileFailure.changed {
            checkDisk()
        } catch {
            status.problem = problem(error, at: url)
        }
    }

    private func problem(_ error: Error, at url: URL) -> Problem {
        FileManager.default.fileExists(atPath: url.path) ? .failed(error.localizedDescription) : .missing
    }

    // MARK: Changes on disk

    /// Loads the file again if another program changed it. With unsaved edits, that is a conflict.
    func checkDisk() {
        guard let url else { return }
        if editor.hasMarkedText() { return schedule() }
        do {
            let disk = try FileContent(reading: url)
            if disk.stamp == stamp {
                // A failed save stays visible until one succeeds.
                if !status.isEdited || needsDecision { status.problem = nil }
                if status.isEdited { schedule() }
            } else if !status.isEdited || (disk.text as NSString).isEqual(editor.text) {
                take(disk)
            } else {
                timer?.invalidate()
                status.problem = .conflict(disk.stamp)
            }
        } catch {
            status.problem = problem(error, at: url)
        }
    }

    private func take(_ disk: FileContent) {
        timer?.invalidate()
        editor.merge(disk.text)
        accept(disk)
        status = Status()
    }

    private func accept(_ disk: FileContent) {
        bom = disk.bom
        stamp = disk.stamp
    }

    // MARK: Decisions by the user

    /// Replaces the version the user was asked about, or creates the file again if it is gone.
    /// Anything newer is a new conflict.
    func keepMine() {
        editor.finishComposing()
        switch status.problem {
        case .conflict(let theirs): write(replacing: theirs)
        case .missing: write(replacing: nil)
        case .failed, nil: break
        }
    }

    func loadTheirs() {
        guard let url else { return }
        do {
            take(try FileContent(reading: url))
        } catch {
            status.problem = problem(error, at: url)
        }
    }

    /// Saves the text in the window under a new name next to the original, and opens that.
    func saveCopy() {
        guard let url else { return }
        editor.finishComposing()
        let copy = url.available(suffix: " (my version)")
        do {
            stamp = try FileContent.write(editor.text, bom: bom, to: copy, replacing: nil)
            timer?.invalidate()
            status = Status()
            self.url = copy
        } catch {
            status.problem = .failed(error.localizedDescription)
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
