import XCTest
@testable import EddaMarkdown

/// Random edits, outside changes, failures and answers in any order. Whatever happens, no version of
/// a file is overwritten unless the user knew it, and no text disappears unless the user let it go.
final class SafetyTests: XCTestCase {
    private static let delay = 0.004
    private var folder: URL!
    private var note: NoteController!
    /// What was last loaded from or saved to the open file.
    private var known = ""
    /// The version that the conflict on the screen is about.
    private var asked: String?
    /// Whether the user typed since `known`, or asked to keep the text.
    private var isWanted = false
    private var isFolderLocked = false
    private var history: [String] = []

    func testNothingIsLostInAnyOrderOfEvents() throws {
        let seeds = ProcessInfo.processInfo.environment["EDDA_SEED"].flatMap(UInt64.init).map { [$0] }
            ?? (0..<40).map { _ in UInt64.random(in: 1...UInt64.max) }
        var seen: Set<String> = []
        for seed in seeds {
            try start()
            var random = Seeded(state: seed)
            for _ in 0..<120 {
                try step(&random)
                if case .conflict(_, let isRenewed) = note.status.question { seen.insert(isRenewed ? "renewed" : "conflict") }
                if note.status.question == .missing { seen.insert("missing") }
                if note.status.failure != nil { seen.insert(note.status.question == nil ? "failure" : "failure with question") }
                if testRun?.failureCount ?? 0 > 0 { return XCTFail("EDDA_SEED=\(seed)\n" + history.suffix(25).joined(separator: "\n")) }
            }
            try end()
        }
        if seeds.count > 1 {
            XCTAssertEqual(seen, ["conflict", "renewed", "missing", "failure", "failure with question"], "the steps reach every state")
        }
    }

    private func start() throws {
        folder = FileManager.default.temporaryDirectory.appending(path: "edda-\(UUID().uuidString)").standardizedFileURL
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = folder.appending(path: "note.md")
        try Data("base".utf8).write(to: url)
        note = NoteController(editor: EditorView.make(), delay: Self.delay)
        try note.open(url)
        (known, asked, isWanted, isFolderLocked, history) = ("base", nil, false, false, [])
    }

    private func end() throws {
        note.close()
        chmod(folder.path, 0o700)
        try FileManager.default.removeItem(at: folder)
    }

    private var path: String { note.url!.path }

    /// What the file holds, also while the app may not read it.
    private func disk() -> String? {
        var details = stat()
        guard stat(path, &details) == 0 else { return nil }
        chmod(path, 0o600)
        defer { chmod(path, details.st_mode & 0o777) }
        return FileManager.default.contents(atPath: path).map { String(decoding: $0, as: UTF8.self) }
    }

    private func step(_ random: inout Seeded) throws {
        switch Int.random(in: 0..<16, using: &random) {
        case 0...2:
            let end = NSRange(location: note.editor.text.length, length: 0)
            isWanted = true
            check("type") { note.editor.perform(Edits.insert("\(history.count) ", over: end)) }
        case 3...5:
            let others = ["base", known, note.editor.string, "other \(history.count)", "other \(history.count)"]
            let new = others.randomElement(using: &random)!
            outside("writes \(new.debugDescription)") { try Data(new.utf8).write(to: note.url!) }
        case 6:
            outside("deletes") { try FileManager.default.removeItem(at: note.url!) }
        case 7:
            let mode: mode_t = [0, 0o400, 0o600, 0o600].randomElement(using: &random)!
            outside("sets permissions \(String(mode, radix: 8))") { chmod(path, mode) }
        case 8:
            isFolderLocked.toggle()
            outside(isFolderLocked ? "locks the folder" : "unlocks the folder") { chmod(folder.path, isFolderLocked ? 0o500 : 0o700) }
        case 9: check("save") { note.save() }
        case 10: check("wait") { RunLoop.main.run(until: .now + 2 * Self.delay) }
        case 11, 12: check("look at the disk") { note.checkDisk() }
        case 13:
            if note.status.question != nil { isWanted = true }
            check("keep mine", mayReplace: asked) { note.keepMine() }
        case 14: check("load theirs", mayDropText: asked != nil) { note.loadTheirs() }
        default:
            isWanted = true
            let (before, old) = (disk(), note.url!)
            check("copy", isCopy: true) { note.saveCopy() }
            if note.url != old {
                chmod(old.path, 0o600)
                XCTAssertEqual(FileManager.default.contents(atPath: old.path).map { String(decoding: $0, as: UTF8.self) }, before)
            }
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
    private func check(_ name: String, mayReplace: String? = nil, mayDropText: Bool = false, isCopy: Bool = false, _ action: () -> Void) {
        let (diskBefore, textBefore, isTyping) = (disk(), note.editor.string, name == "type")
        let (wasWanted, before) = (isWanted, note.status)
        action()
        let (diskAfter, text) = (disk(), note.editor.string)
        history.append("\(name): file \(diskAfter ?? "none"), text \(text), \(note.status)")

        if !isCopy, diskBefore != diskAfter {
            XCTAssertEqual(diskAfter, text, "the app only writes the text in the window")
            if let diskBefore {
                XCTAssertTrue(diskBefore == mayReplace || (diskBefore == known && (asked == nil || name == "keep mine")), "overwrote an unknown version")
            } else {
                XCTAssertEqual(name, "keep mine", "created a deleted file without asking")
            }
        }
        if text != textBefore, !isTyping {
            XCTAssertTrue(mayDropText || !wasWanted, "dropped text")
            XCTAssertEqual(text, diskAfter, "loaded something that is not in the file")
        }
        if !note.hasUnsavedText {
            // Everything in the window is, or was until another program changed it, in the file.
            if isWanted || text != textBefore { XCTAssertEqual(text, diskAfter, "says that unsaved text is safe") }
            known = text
            isWanted = false
        }
        if case .conflict = note.status.question {
            // A new question is about what is on disk now, and an old one stays about its version.
            if note.status.question != before.question { asked = diskAfter }
        } else {
            asked = nil
        }
    }
}
