import XCTest
@testable import EddaMarkdown

/// Random edits, outside changes, failures and answers in any order. Whatever happens, no version of
/// a file is overwritten unless the user knew it, and no text disappears unless the user let it go.
final class SafetyTests: XCTestCase {
    private static let delay = 0.004
    private var folder: URL!
    private var note: NoteController!
    /// A byte order mark at the start of a file. In a text, this can be a character, too.
    private static let mark = "\u{FEFF}"
    private static let contents = ["base", mark + "base", "A" + mark + "base"]
    /// Whether the text came from a file with a byte order mark. The user cannot see or edit that.
    private var hasMark = false
    /// What was last loaded from or saved to the open file.
    private var known = ""
    /// The version that the conflict on the screen is about.
    private var asked: String?
    /// Whether a conflict came up that is not settled. The app is not trusted to remember that.
    private var isDisputed = false
    /// Whether the user typed since `known`, or asked to keep the text.
    private var isWanted = false
    /// Whether saving failed and nothing happened since that would be a reason to try again.
    private var hasFailed = false
    private var folderMode: mode_t = 0o700
    private var history: [String] = []

    func testNothingIsLostInAnyOrderOfEvents() throws {
        let seeds = ProcessInfo.processInfo.environment["EDDA_SEED"].flatMap(UInt64.init).map { [$0] }
            ?? (0..<40).map { _ in UInt64.random(in: 1...UInt64.max) }
        var seen: Set<String> = []
        for seed in seeds {
            var random = Seeded(state: seed)
            try start(with: Self.contents.randomElement(using: &random)!)
            for _ in 0..<120 {
                try step(&random)
                if case .conflict(_, let isRenewed) = note.status.question { seen.insert(isRenewed ? "renewed" : "conflict") }
                if note.status.question == .missing { seen.insert("missing") }
                if note.status.readFailure != nil { seen.insert("read failure") }
                if note.status.saveFailure != nil { seen.insert(note.status.question == nil ? "failure" : "failure with question") }
                if testRun?.failureCount ?? 0 > 0 { 
                    let steps = history.suffix(25).joined(separator: "\n").replacing(Self.mark, with: "<FEFF>")
                    return XCTFail("EDDA_SEED=\(seed)\n" + steps)
                }
            }
            try end()
        }
        if seeds.count > 1 {
            XCTAssertEqual(seen, ["conflict", "renewed", "missing", "read failure", "failure", "failure with question"], "the steps reach every state")
        }
    }

    private func start(with content: String) throws {
        folder = FileManager.default.temporaryDirectory.appending(path: "edda-\(UUID().uuidString)").standardizedFileURL
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = folder.appending(path: "note.md")
        try Data(content.utf8).write(to: url)
        note = NoteController(editor: EditorView.make(), delay: Self.delay)
        try note.open(url)
        (known, asked, isDisputed, isWanted, hasFailed, folderMode, history) = (content, nil, false, false, false, 0o700, [])
        hasMark = content.hasPrefix(Self.mark)
    }

    private func end() throws {
        note.close()
        chmod(folder.path, 0o700)
        try FileManager.default.removeItem(at: folder)
    }

    private var path: String { note.url!.path }

    /// What the file has to hold for this text to be safe.
    private var text: String { (hasMark ? Self.mark : "") + note.editor.string }

    /// What the file holds, also while the app may not read it.
    private func disk() -> String? {
        chmod(folder.path, 0o700)
        defer { chmod(folder.path, folderMode) }
        var details = stat()
        guard stat(path, &details) == 0 else { return nil }
        chmod(path, 0o600)
        defer { chmod(path, details.st_mode & 0o777) }
        return FileManager.default.contents(atPath: path).map { String(decoding: $0, as: UTF8.self) }
    }

    private func step(_ random: inout Seeded) throws {
        switch Int.random(in: 0..<20, using: &random) {
        case 0...2:
            isWanted = true
            check("type", isTyping: true) { note.editor.insertText("\(history.count) ", replacementRange: none) }
        case 19:
            guard note.editor.text.length > 0 else { return }
            isWanted = true
            check("delete the first character", isTyping: true) {
                note.editor.insertText("", replacementRange: NSRange(location: 0, length: 1))
            }
        case 3...8: interfere(&random)
        case 9: try leave(isOpeningAnother: Bool.random(using: &random))
        case 10: check("wait") { RunLoop.main.run(until: .now + 2 * Self.delay) }
        case 11, 12: check("look at the disk") { note.checkDisk() }
        case 13:
            // What matters most is what happens while the user makes up their mind.
            if Bool.random(using: &random) { interfere(&random) }
            if note.status.question != nil { isWanted = true }
            check("keep mine", mayReplace: asked, mayCreate: note.status.question == .missing) { note.keepMine() }
        case 14:
            if Bool.random(using: &random) { interfere(&random) }
            check("load theirs", mayLoad: asked) { note.loadTheirs() }
        case 15, 16:
            isWanted = true
            check("start typing", isTyping: true) {
                note.editor.setMarkedText("か", selectedRange: NSRange(location: 1, length: 0), replacementRange: none)
            }
        case 17:
            let new = folder.appending(path: "renamed \(history.count).md")
            // The app does the same, and leaves it at the old name if that fails.
            guard folderMode == 0o700, disk() != nil else { return }
            try FileManager.default.moveItem(at: note.url!, to: new)
            check("rename", isMove: true) { note.moved(to: new) }
        default:
            isWanted = true
            let (before, old) = (disk(), note.url!)
            check("copy", isMove: true) { note.saveCopy() }
            if note.url != old {
                chmod(old.path, 0o600)
                XCTAssertEqual(FileManager.default.contents(atPath: old.path).map { String(decoding: $0, as: UTF8.self) }, before)
            }
        }
    }

    private let none = NSRange(location: NSNotFound, length: 0)

    /// Closing a note is only fine if the file has its text. Then another one may be opened.
    private func leave(isOpeningAnother: Bool) throws {
        var canLeave = false
        check("save") { canLeave = note.save() }
        guard canLeave else { return }
        XCTAssertEqual(disk(), text, "the text would be gone")
        guard isOpeningAnother, folderMode == 0o700 else { return }
        let next = folder.appending(path: "next \(history.count).md")
        let content = Self.contents[history.count % Self.contents.count]
        try Data(content.utf8).write(to: next)
        try note.open(next)
        (known, asked, isDisputed, isWanted, hasFailed) = (content, nil, false, false, false)
        hasMark = content.hasPrefix(Self.mark)
        history.append("opened another note")
    }

    private func interfere(_ random: inout Seeded) {
        switch Int.random(in: 0..<6, using: &random) {
        case 0...2:
            let others = ["base", known, text, Self.mark + text, note.editor.string, "other \(history.count)", "other \(history.count)"].map { Data($0.utf8) }
            let new = (others + [Data("not text \(history.count) ".utf8) + [0xFF]]).randomElement(using: &random)!
            outside("writes \(String(decoding: new, as: UTF8.self))") { try new.write(to: note.url!) }
        case 3:
            outside("deletes") { try FileManager.default.removeItem(at: note.url!) }
        case 4:
            let mode: mode_t = [0, 0o400, 0o600, 0o600].randomElement(using: &random)!
            outside("sets permissions \(String(mode, radix: 8))") { chmod(path, mode) }
        default:
            folderMode = folderMode == 0o700 ? [0, 0o500].randomElement(using: &random)! : 0o700
            outside("sets folder permissions \(String(folderMode, radix: 8))") { chmod(folder.path, folderMode) }
        }
    }

    /// Another program does something, which may fail. The app does not know about it yet.
    private func outside(_ name: String, _ action: () throws -> Void) {
        do {
            try action()
            history.append("another program \(name)")
        } catch {
            history.append("another program \(name): \(error.localizedDescription)")
        }
    }

    /// Lets the app do something and checks what became of the file and the text.
    private func check(
        _ name: String, mayReplace: String? = nil, mayCreate: Bool = false, mayLoad: String? = nil,
        isTyping: Bool = false, isMove: Bool = false, _ action: () -> Void
    ) {
        let (diskBefore, textBefore, wasWanted, before) = (disk(), text, isWanted, note.status.question)
        action()
        let diskAfter = disk()
        let hasLooked = before != nil || ["save", "look at the disk"].contains(name)
        if !note.hasUnsavedText, !isMove, hasLooked, !isWanted || mayLoad != nil {
            // The user wanted nothing else, so this may be another version.
            if diskAfter == Self.mark + note.editor.string { hasMark = true } else if diskAfter == note.editor.string { hasMark = false }
        }
        let text = text
        history.append("\(name): file \(diskAfter ?? "none"), text \(text), \(note.status)")

        if !isMove, diskBefore != diskAfter {
            XCTAssertEqual(diskAfter, text, "the app only writes the text in the window")
            if let diskBefore {
                XCTAssertTrue(diskBefore == mayReplace || (diskBefore == known && !isDisputed), "overwrote a version without asking")
            } else {
                XCTAssertTrue(mayCreate, "created a deleted file without asking")
            }
        }
        // Something that other programs do is no reason to try a failed save again.
        if name == "wait" || name == "look at the disk" {
            XCTAssertTrue(!hasFailed || diskBefore == diskAfter, "tried again by itself")
        }
        hasFailed = (hasFailed || name == "save") && !isTyping && isWanted && note.hasUnsavedText && note.status.question == nil
        if text != textBefore, !isTyping {
            XCTAssertTrue(!wasWanted || text == mayLoad, "dropped text for something the user was not asked about")
            XCTAssertEqual(text, diskAfter, "loaded something that is not in the file")
        }
        if !note.hasUnsavedText {
            // Everything in the window is, or was until another program changed it, in the file.
            if isWanted || isDisputed || text != textBefore { XCTAssertEqual(text, diskAfter, "says that unsaved text is safe") }
            known = text
            (isWanted, isDisputed) = (false, false)
        }
        if case .conflict = note.status.question {
            // A new question is about what is on disk now, and an old one stays about its version.
            if note.status.question != before { asked = diskAfter }
            isDisputed = true
        } else {
            asked = nil
        }
        XCTAssertTrue(!isDisputed || note.status.question != nil, "forgot to ask")
    }
}
