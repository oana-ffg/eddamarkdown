import AppKit

/// The open document: loading, saving, and noticing changes by other programs.
final class NoteController {
    /// Something only the user can decide. Until then, the file is not touched.
    enum Question: Equatable {
        /// Another program changed the file while there were unsaved edits. This is about the
        /// version with this stamp. If yet another one was found on the answer, it is renewed.
        case conflict(UInt64, isRenewed: Bool)
        /// Another program deleted or moved the file.
        case missing
    }

    struct Status: Equatable {
        var isEdited = false
        /// Stays until the user answers or nothing is left to decide, whatever fails meanwhile.
        var question: Question?
        /// Why the last attempt to read or save did not work.
        var failure: String?
    }

    let editor: EditorView
    private(set) var url: URL? { didSet { if url != oldValue { onMove() } } }
    private(set) var status = Status() { didSet { if status != oldValue { onStatusChange() } } }
    /// Called when another file is open, or the same one at another place.
    var onMove: () -> Void = {}
    var onStatusChange: () -> Void = {}
    /// Called with a message that the user must not miss, whatever happens to the document.
    var onRescue: (String) -> Void = { _ in }
    /// The version on disk that the text is based on.
    private var bom = false
    private var stamp: UInt64 = 0
    private var timer: Timer?
    /// How long after the last edit the document is saved.
    private let delay: TimeInterval

    init(editor: EditorView, delay: TimeInterval = 1) {
        self.editor = editor
        self.delay = delay
        editor.onEdit = { [weak self] in self?.edited() }
    }

    /// Whether the text in the window exists nowhere else.
    var hasUnsavedText: Bool { status.isEdited || status.question == .missing }

    /// Shows another document. The caller has made sure that nothing unsaved is lost.
    func open(_ url: URL) throws {
        let content = try FileContent(reading: url)
        show(content.text, at: url)
        accept(content)
    }

    func close() { show("", at: nil) }

    private func show(_ text: String, at url: URL?) {
        stopTimer()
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
        guard status.question == nil else { return }
        stopTimer()
        startTimer()
    }

    private func stopTimer() {
        timer?.invalidate()
        timer = nil
    }

    /// Leaves a running timer alone. Only the user's edits put off saving.
    private func startTimer() {
        guard timer == nil else { return }
        timer = .scheduledTimer(withTimeInterval: delay, repeats: false) { [weak self] _ in self?.catchUp() }
    }

    /// Does what an edit or a change on disk left to do.
    private func catchUp() {
        timer = nil
        // Half-typed characters of an input method are not text yet.
        if editor.hasMarkedText() { return startTimer() }
        if status.isEdited, status.question == nil { save() } else { checkDisk() }
    }

    /// Saves unsaved edits. Returns whether the document can go away without losing text.
    @discardableResult
    func save() -> Bool {
        editor.finishComposing()
        stopTimer()
        if status.isEdited, status.question == nil { write(replacing: stamp) }
        return !hasUnsavedText
    }

    private func write(replacing expected: UInt64?) {
        guard let url else { return }
        let isAnswer = status.question != nil
        do {
            stamp = try FileContent.write(editor.text, bom: bom, to: url, replacing: expected)
            status = Status()
        } catch FileFailure.changed {
            // The question was answered. If there is another one now, it is about another version.
            status.question = nil
            compare(isAnswer: isAnswer)
        } catch FileFailure.rescued(let message) {
            status.question = nil
            compare(isAnswer: true)
            onRescue(message)
        } catch FileFailure.missing(let message) {
            if status.question == .missing { status.failure = message }
            status.question = .missing
        } catch {
            status.failure = error.localizedDescription
        }
    }

    // MARK: Changes on disk

    /// Loads the file again if another program changed it. With unsaved edits, that is a conflict.
    func checkDisk() {
        if editor.hasMarkedText() { startTimer() } else { compare(isAnswer: false) }
    }

    private func compare(isAnswer: Bool) {
        guard let url else { return }
        do {
            let disk = try FileContent(reading: url)
            if !status.isEdited || (disk.text as NSString).isEqual(editor.text) {
                take(disk)
            } else if case .conflict = status.question {
                // Stays about the version the user is being asked about, whatever is on disk now.
                status.failure = nil
            } else if disk.stamp == stamp {
                status.question = nil
                // A failed save is not tried again here. It changes the folder itself, so it would never end.
                if status.failure == nil { startTimer() }
            } else {
                stopTimer()
                status = Status(isEdited: true, question: .conflict(disk.stamp, isRenewed: isAnswer))
            }
        } catch FileFailure.missing {
            if status.question == nil { status.question = .missing }
        } catch {
            status.failure = error.localizedDescription
        }
    }

    private func take(_ disk: FileContent) {
        stopTimer()
        // Merging forgets what can be undone, so only do it for a real change.
        if !(disk.text as NSString).isEqual(editor.text) { editor.merge(disk.text) }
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
        // Also without edits, this text is what the user wants now.
        status.isEdited = true
        switch status.question {
        case .conflict(let theirs, _): write(replacing: theirs)
        case .missing: write(replacing: nil)
        case nil: break
        }
    }

    /// Shows the version the user was asked about. Anything newer is a new conflict.
    func loadTheirs() {
        guard let url, case .conflict(let theirs, _) = status.question else { return }
        editor.finishComposing()
        do {
            let disk = try FileContent(reading: url)
            if disk.stamp == theirs {
                take(disk)
            } else {
                status = Status(isEdited: true, question: .conflict(disk.stamp, isRenewed: true))
            }
        } catch {
            status.failure = error.localizedDescription
        }
    }

    /// Saves the text in the window under a new name next to the original, and opens that.
    /// Returns whether that worked.
    @discardableResult
    func saveCopy() -> Bool {
        guard let url else { return false }
        editor.finishComposing()
        // Also without edits, this text is what the user wants to keep, even if copying fails.
        status.isEdited = true
        let copy = url.available(suffix: " (my version)")
        do {
            stamp = try FileContent.write(editor.text, bom: bom, to: copy, replacing: nil)
        } catch {
            status.failure = error.localizedDescription
            return false
        }
        stopTimer()
        status = Status()
        self.url = copy
        return true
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
