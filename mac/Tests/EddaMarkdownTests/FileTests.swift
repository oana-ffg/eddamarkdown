import XCTest
@testable import EddaMarkdown

final class FileTests: XCTestCase {
    private var folder: URL!
    private let saved = NoteController.Status()
    private static let delay = 0.15

    /// Long enough for anything that wants to save by itself.
    private func waitForAutosave() { RunLoop.main.run(until: .now + 3 * Self.delay) }

    private func isConflict(_ note: NoteController) -> Bool {
        if case .conflict = note.status.question { true } else { false }
    }

    private func waitUntilSaved(_ note: NoteController) {
        wait(for: [expectation(for: NSPredicate { [saved] _, _ in note.status == saved }, evaluatedWith: nil)], timeout: 4)
    }

    override func setUpWithError() throws {
        folder = FileManager.default.temporaryDirectory.appending(path: "edda-\(UUID().uuidString)").standardizedFileURL
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws { try FileManager.default.removeItem(at: folder) }

    private func file(_ name: String, _ text: String) throws -> URL {
        let url = folder.appending(path: name)
        try Data(text.utf8).write(to: url)
        return url
    }

    private func text(_ url: URL) throws -> String { String(decoding: try Data(contentsOf: url), as: UTF8.self) }

    private func opened(_ text: String) throws -> (NoteController, URL) {
        let url = try file("note.md", text)
        let note = NoteController(editor: EditorView.make(), delay: Self.delay)
        try note.open(url)
        return (note, url)
    }

    private func type(_ text: String, into note: NoteController) {
        note.editor.perform(Edits.insert(text, over: note.editor.selectedRange()))
    }

    func testOnlyTypedTextChanges() throws {
        let original = "\u{FEFF}# One  \r\ntwo\n\n\tthree 🐈 "
        let (note, url) = try opened(original)
        XCTAssertEqual(try text(url), original)
        type("x", into: note)
        XCTAssertTrue(note.status.isEdited)
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url).unicodeScalars.map(\.value), "\u{FEFF}x# One  \r\ntwo\n\n\tthree 🐈 ".unicodeScalars.map(\.value))
    }

    func testEditsAreSavedByThemselves() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        waitUntilSaved(note)
        XCTAssertEqual(try text(url), "xone")
    }

    func testAnotherProgramsChangeIsLoadedWhenNothingIsUnsaved() throws {
        let (note, url) = try opened("one")
        _ = try file("note.md", "one and two")
        note.checkDisk()
        XCTAssertEqual(note.editor.string, "one and two")
        XCTAssertEqual(note.status, saved)
        type("x", into: note)
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url), "xone and two")
    }

    func testConflictsWriteNothingUntilDecided() throws {
        let (note, url) = try opened("one")
        type("mine ", into: note)
        _ = try file("note.md", "theirs")
        XCTAssertFalse(note.save())
        XCTAssertTrue(isConflict(note))
        type("more ", into: note)
        XCTAssertFalse(note.save())
        XCTAssertEqual(try text(url), "theirs")
        note.keepMine()
        XCTAssertEqual(note.status, saved)
        XCTAssertEqual(try text(url), "mine more one")
    }

    func testConflictsCanTakeTheirsOrSaveACopy() throws {
        let (note, url) = try opened("one")
        type("mine ", into: note)
        _ = try file("note.md", "theirs")
        note.checkDisk()
        XCTAssertTrue(isConflict(note))
        note.saveCopy()
        XCTAssertEqual(note.status, saved)
        XCTAssertEqual(note.url?.lastPathComponent, "note (my version).md")
        XCTAssertEqual(try text(note.url!), "mine one")
        XCTAssertEqual(try text(url), "theirs")

        try note.open(url)
        type("mine ", into: note)
        _ = try file("note.md", "theirs again")
        note.checkDisk()
        note.loadTheirs()
        XCTAssertEqual(note.editor.string, "theirs again")
        XCTAssertEqual(note.status, saved)
    }

    func testADeletedFileIsNotRecreatedWithoutAsking() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        try FileManager.default.removeItem(at: url)
        XCTAssertFalse(note.save())
        XCTAssertEqual(note.status.question, .missing)
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))
        note.keepMine()
        XCTAssertEqual(try text(url), "xone")
    }

    func testEditsAreSavedWhenAMissingFileComesBack() throws {
        let (note, url) = try opened("base")
        type("mine ", into: note)
        let away = folder.appending(path: "away")
        try FileManager.default.moveItem(at: url, to: away)
        XCTAssertFalse(note.save())
        try FileManager.default.moveItem(at: away, to: url)
        note.checkDisk()
        XCTAssertEqual(note.status, .init(isEdited: true))
        waitUntilSaved(note)
        XCTAssertEqual(try text(url), "mine base")
    }

    func testDecisionsOnlyCoverTheVersionTheyWereAbout() throws {
        let (note, url) = try opened("one")
        type("mine ", into: note)
        _ = try file("note.md", "second")
        note.checkDisk()
        _ = try file("note.md", "third")
        note.keepMine()
        guard case .conflict(_, isRenewed: true) = note.status.question else { return XCTFail("\(note.status)") }
        XCTAssertEqual(try text(url), "third")
        note.keepMine()
        XCTAssertEqual(try text(url), "mine one")

        type("more ", into: note)
        try FileManager.default.removeItem(at: url)
        note.checkDisk()
        _ = try file("note.md", "created again")
        note.keepMine()
        XCTAssertTrue(isConflict(note))
        XCTAssertEqual(try text(url), "created again")
    }

    func testAShownConflictStaysAboutItsVersion() throws {
        let (note, url) = try opened("one")
        type("mine ", into: note)
        _ = try file("note.md", "second")
        note.checkDisk()
        for decide in [note.keepMine, note.loadTheirs] {
            _ = try file("note.md", "another \(UUID())")
            let newest = try text(url)
            note.checkDisk()
            decide()
            guard case .conflict(_, isRenewed: true) = note.status.question else { return XCTFail("\(note.status)") }
            XCTAssertEqual(try text(url), newest)
            XCTAssertEqual(note.editor.string, "mine one")
        }
        note.loadTheirs()
        XCTAssertEqual(note.editor.string, try text(url))
        XCTAssertEqual(note.status, saved)
    }

    func testLoadTheirsNeverSavesMine() throws {
        let (note, url) = try opened("base")
        type("mine ", into: note)
        _ = try file("note.md", "theirs")
        note.checkDisk()
        _ = try file("note.md", "base")
        note.loadTheirs()
        note.checkDisk()
        waitForAutosave()
        XCTAssertTrue(isConflict(note))
        XCTAssertEqual(try text(url), "base")
        note.loadTheirs()
        XCTAssertEqual(note.editor.string, "base")
        XCTAssertEqual(note.status, saved)
    }

    /// Whatever fails while the user is being asked, only their answer may end the question.
    func testFailuresDoNotAnswerAConflict() throws {
        let failures: [String: (NoteController) -> Void] = [
            "load theirs": { $0.loadTheirs() }, "keep mine": { $0.keepMine() }, "copy": { $0.saveCopy() }, "look": { $0.checkDisk() },
        ]
        for (name, fail) in failures {
            for block in ["unreadable", "missing"] where !(name == "keep mine" && block == "missing") {
                let (note, url) = try opened("base")
                type("mine ", into: note)
                _ = try file("note.md", "theirs")
                note.checkDisk()
                _ = try file("note.md", "base")
                note.loadTheirs()

                let away = folder.appending(path: "away")
                if block == "missing" { try FileManager.default.moveItem(at: url, to: away) } else { chmod(url.path, 0) }
                chmod(folder.path, 0o500)
                fail(note)
                chmod(folder.path, 0o700)
                if block == "missing" { try FileManager.default.moveItem(at: away, to: url) } else { chmod(url.path, 0o600) }

                XCTAssertTrue(isConflict(note), "\(name), \(block)")
                XCTAssertFalse(note.save())
                note.checkDisk()
                type("more ", into: note)
                waitForAutosave()
                XCTAssertFalse(note.save())
                XCTAssertEqual(try text(url), "base", "\(name), \(block)")
                note.loadTheirs()
                XCTAssertEqual(note.editor.string, "base")
                XCTAssertEqual(note.status, saved)
            }
        }
    }

    func testSavingADeletedNoteAgainSaysWhyItFailed() throws {
        let (note, url) = try opened("one")
        try FileManager.default.removeItem(at: url)
        note.checkDisk()
        XCTAssertNil(note.status.saveFailure)
        chmod(folder.path, 0o500)
        note.keepMine()
        XCTAssertNotNil(note.status.saveFailure)
        XCTAssertEqual(note.status.question, .missing)
        chmod(folder.path, 0o700)
        note.keepMine()
        XCTAssertEqual(try text(url), "one")
    }

    func testAFailedSaveIsNotRepeatedByItself() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        chmod(url.path, 0o400)
        XCTAssertFalse(note.save())
        // Neither does a file that cannot be read for a moment make the failure forgotten.
        chmod(url.path, 0)
        note.checkDisk()
        chmod(url.path, 0o600)
        note.checkDisk()
        waitForAutosave()
        XCTAssertEqual(try text(url), "one")
        XCTAssertNotNil(note.status.saveFailure)
        type("y", into: note)
        waitUntilSaved(note)
        XCTAssertEqual(try text(url), "xyone")
    }

    func testTheLastCopyOfADeletedNoteIsNotDropped() throws {
        let (note, url) = try opened("one")
        try FileManager.default.removeItem(at: url)
        note.checkDisk()
        XCTAssertEqual(note.status.question, .missing)
        chmod(folder.path, 0o500)
        XCTAssertFalse(note.saveCopy())
        XCTAssertFalse(note.save(), "the text exists nowhere else")
        chmod(folder.path, 0o700)

        _ = try file("note.md", "different")
        note.checkDisk()
        XCTAssertTrue(isConflict(note), "the user wanted a copy of this text")
        XCTAssertEqual(note.editor.string, "one")
        note.loadTheirs()

        try FileManager.default.removeItem(at: url)
        note.checkDisk()
        _ = try file("note.md", "created again")
        note.keepMine()
        XCTAssertTrue(isConflict(note))
        XCTAssertEqual(note.editor.string, "different")
        XCTAssertEqual(try text(url), "created again")
    }

    /// The file may be gone, and then the window has the last copy.
    func testANoteInAFolderThatCannotBeReadIsNotLeft() throws {
        let (note, _) = try opened("one")
        chmod(folder.path, 0)
        defer { chmod(folder.path, 0o700) }
        note.checkDisk()
        XCTAssertNotNil(note.status.readFailure)
        XCTAssertFalse(note.save())
        XCTAssertNil(note.status.question)
    }

    func testOtherChangesOnDiskDoNotPutOffSaving() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        for _ in 0..<8 {
            RunLoop.main.run(until: .now + Self.delay / 3)
            note.checkDisk()
        }
        XCTAssertEqual(try text(url), "xone")
    }

    func testLookingAtTheDiskKeepsUndo() throws {
        let (note, _) = try opened("one")
        // The window owns the undo manager.
        let window = NSWindow(contentRect: .zero, styleMask: [.titled], backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = note.editor
        type("x", into: note)
        note.editor.undoManager?.undo()
        note.checkDisk()
        XCTAssertEqual(note.status, saved)
        XCTAssertTrue(note.editor.undoManager?.canRedo ?? false)
    }

    func testTextThatNowStartsLikeAByteOrderMarkCanBeUndone() throws {
        let (note, url) = try opened("A\u{FEFF}B")
        let window = NSWindow(contentRect: .zero, styleMask: [.titled], backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = note.editor
        note.editor.setSelectedRange(NSRange(location: 0, length: 1))
        type("", into: note)
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url), "\u{FEFF}B")
        note.checkDisk()
        note.editor.undoManager?.undo()
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url), "A\u{FEFF}B")
    }

    func testDeletingWhatLooksLikeAByteOrderMarkIsAChange() throws {
        let (note, url) = try opened("A\u{FEFF}B")
        for expected in ["\u{FEFF}B", "B"] {
            note.editor.setSelectedRange(NSRange(location: 0, length: 1))
            type("", into: note)
            note.checkDisk()
            XCTAssertTrue(note.status.isEdited)
            XCTAssertTrue(note.save())
            XCTAssertEqual(try Data(contentsOf: url), Data(expected.utf8))
        }
    }

    func testTextThatOnlyLooksTheSameIsAChange() throws {
        let (note, url) = try opened("caf\u{E9}")
        _ = try file("note.md", "cafe\u{301}")
        note.checkDisk()
        type("x", into: note)
        XCTAssertTrue(note.save())
        XCTAssertEqual(Array(try text(url).utf16), Array("xcafe\u{301}".utf16))
    }

    func testAFileThatCannotBeReadIsNotSavedOver() throws {
        let (note, url) = try opened("one")
        try Data([0x63, 0xE9]).write(to: url)
        note.checkDisk()
        XCTAssertNotNil(note.status.readFailure)
        XCTAssertFalse(note.save(), "this may be the only copy of the text")
        XCTAssertEqual(try Data(contentsOf: url), Data([0x63, 0xE9]))
        _ = try file("note.md", "two")
        note.checkDisk()
        XCTAssertEqual(note.status, saved)
        XCTAssertEqual(note.editor.string, "two")
    }

    func testHalfTypedCharactersAreNotSaved() throws {
        let (note, url) = try opened("abc")
        note.editor.setSelectedRange(NSRange(location: 1, length: 1))
        note.editor.setMarkedText("ka", selectedRange: NSRange(location: 2, length: 0), replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssertTrue(note.editor.hasMarkedText())
        waitForAutosave()
        XCTAssertEqual(try text(url), "abc")
        note.editor.insertText("か", replacementRange: NSRange(location: NSNotFound, length: 0))
        waitUntilSaved(note)
        XCTAssertEqual(try text(url), "aかc")
        note.editor.setMarkedText("ka", selectedRange: NSRange(location: 2, length: 0), replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssertTrue(note.save())
        XCTAssertFalse(note.editor.hasMarkedText())
        XCTAssertEqual(try text(url), "aかkac")
    }

    func testBrokenCharactersAreNeverReplacedSilently() throws {
        let (note, url) = try opened("a🐈b")
        note.editor.insertText("x", replacementRange: NSRange(location: 2, length: 1))
        XCTAssertFalse(note.save())
        XCTAssertNotNil(note.status.saveFailure)
        XCTAssertEqual(try text(url), "a🐈b")
    }

    /// An answer is about the version on the screen. If that one is gone, the old one needs a new answer too.
    func testAnAnswerDoesNotCoverTheVersionBeforeIt() throws {
        for way in ["at once", "after it was gone", "after it was not text"] {
            let (note, url) = try opened("base")
            type("mine ", into: note)
            _ = try file("note.md", "theirs")
            XCTAssertFalse(note.save())
            switch way {
            case "after it was gone": try FileManager.default.removeItem(at: url)
            case "after it was not text": try Data([0xFF]).write(to: url)
            default: _ = try file("note.md", "base")
            }
            note.keepMine()
            _ = try file("note.md", "base")
            note.checkDisk()
            XCTAssertTrue(isConflict(note), way)
            waitForAutosave()
            XCTAssertFalse(note.save(), way)
            XCTAssertEqual(try text(url), "base", way)
            note.keepMine()
            // While it could not be read, the question was still about their version.
            if way == "after it was not text" {
                XCTAssertEqual(try text(url), "base", way)
                note.keepMine()
            }
            XCTAssertEqual(try text(url), "mine base", way)
        }
    }

    func testANoteDeletedAMomentAgoIsNotLeft() throws {
        let (note, url) = try opened("base")
        try FileManager.default.removeItem(at: url)
        XCTAssertFalse(note.save())
        XCTAssertEqual(note.status.question, .missing)
    }

    func testAFailedCopyStaysReportedWhileTheFileCanBeRead() throws {
        let (note, _) = try opened("base")
        type("mine ", into: note)
        _ = try file("note.md", "theirs")
        note.checkDisk()
        chmod(folder.path, 0o500)
        note.saveCopy()
        note.checkDisk()
        chmod(folder.path, 0o700)
        XCTAssertNotNil(note.status.saveFailure)
    }

    func testSavingGoesOnWhenAMissingFileIsBackAndReadable() throws {
        let (note, url) = try opened("base")
        type("mine ", into: note)
        let away = folder.appending(path: "away")
        try FileManager.default.moveItem(at: url, to: away)
        note.checkDisk()
        try FileManager.default.moveItem(at: away, to: url)
        chmod(url.path, 0)
        note.checkDisk()
        XCTAssertNotNil(note.status.readFailure)
        chmod(url.path, 0o600)
        note.checkDisk()
        waitForAutosave()
        XCTAssertEqual(try text(url), "mine base")
    }

    func testTheOpenFileIsKnownAfterSavingACopy() throws {
        let (note, _) = try opened("one")
        var moves: [String?] = []
        note.onMove = { moves.append(note.url?.lastPathComponent) }
        type("x", into: note)
        note.saveCopy()
        note.close()
        XCTAssertEqual(moves, ["note (my version).md", nil])
    }

    func testAFailedSaveKeepsTheTextAndCanBeRepeated() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        try FileManager.default.setAttributes([.posixPermissions: 0o500], ofItemAtPath: folder.path)
        XCTAssertFalse(note.save())
        XCTAssertNotNil(note.status.saveFailure)
        XCTAssertEqual(note.editor.string, "xone")
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: folder.path)
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url), "xone")
    }

    func testFilesThatAreNotTextStayClosed() throws {
        let (note, url) = try opened("one")
        let binary = folder.appending(path: "binary.md")
        try Data([0x63, 0xE9, 0x00]).write(to: binary)
        XCTAssertThrowsError(try note.open(binary))
        XCTAssertEqual(note.url, url)
        XCTAssertEqual(note.editor.string, "one")
    }

    func testFoldersListDocumentsInFinderOrder() throws {
        for name in ["b10.md", "b9.md", "A.txt", "picture.png", ".hidden.md"] { _ = try file(name, "") }
        try FileManager.default.createDirectory(at: folder.appending(path: "zoo"), withIntermediateDirectories: true)
        try FileManager.default.createSymbolicLink(at: folder.appending(path: "loop"), withDestinationURL: folder)
        XCTAssertEqual(try FolderNode.contents(of: folder).map(\.url.lastPathComponent), ["zoo", "A.txt", "b9.md", "b10.md"])
    }

    func testChangedFoldersAreReported() throws {
        let place = folder.resolvingSymlinksInPath()
        let reported = expectation(description: "change")
        reported.assertForOverFulfill = false
        let watcher = FolderWatcher { if $0.contain(place.standardizedFileURL.path) { reported.fulfill() } }
        XCTAssertTrue(watcher.watch([place.path]))
        _ = try file("new.md", "")
        wait(for: [reported], timeout: 5)
        XCTAssertFalse(FolderWatcher.Changes.folders(["/a"]).contain("/b"))
        XCTAssertTrue(FolderWatcher.Changes.unknown.contain("/b"))
    }

    func testQuickOpenReportsWhatItCannotRead() throws {
        _ = try file("a.md", "")
        let locked = folder.appending(path: "locked")
        try FileManager.default.createDirectory(at: locked, withIntermediateDirectories: true, attributes: [.posixPermissions: 0])
        defer { chmod(locked.path, 0o700) }
        let found = QuickOpen.find(in: [folder])
        XCTAssertEqual(found.entries.map(\.url.lastPathComponent), ["a.md"])
        XCTAssertEqual(found.unreadable, [locked.path])
    }

    func testPicturesOutsideTheProjectAreNotRead() throws {
        let pixel = try XCTUnwrap(NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: 2, pixelsHigh: 2, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
            isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)?.representation(using: .png, properties: [:]))
        let project = folder.appending(path: "project", directoryHint: .isDirectory)
        let notes = project.appending(path: "notes", directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: notes, withIntermediateDirectories: true)
        try pixel.write(to: folder.appending(path: "outside.png"))
        try pixel.write(to: project.appending(path: "inside.png"))
        try FileManager.default.createSymbolicLink(
            at: notes.appending(path: "link.png"), withDestinationURL: folder.appending(path: "outside.png"))
        let text = "![](../inside.png)\n![](../../outside.png)\n![](link.png)\n![](\(folder.path)/outside.png)\n"
        let pictures = Pictures()
        pictures.folder = notes
        func drawn() -> [Int] {
            pictures.forget()
            pictures.update(Analysis(of: text as NSString), in: text as NSString, width: 100)
            return (text as NSString).lines(in: NSRange(location: 0, length: text.utf16.count)).indices.filter {
                pictures.on(line: (text as NSString).lines(in: NSRange(location: 0, length: text.utf16.count))[$0].location) != nil
            }
        }
        XCTAssertEqual(drawn(), [])
        pictures.projects = [project]
        XCTAssertEqual(drawn(), [0])

        // What was allowed once is checked again before it is drawn.
        let picture = try XCTUnwrap(pictures.on(line: 0))
        XCTAssertTrue(pictures.canDraw(picture))
        let inside = project.appending(path: "inside.png")
        try FileManager.default.removeItem(at: inside)
        try FileManager.default.createSymbolicLink(at: inside, withDestinationURL: folder.appending(path: "outside.png"))
        XCTAssertFalse(pictures.canDraw(picture))
    }

    func testQuickOpenPrefersFileNames() {
        let paths = ["notes/cats/weights.md", "notes/x/cats.md", "notes/dogs.md", "notes/kød.md"]
        let entries = paths.map { QuickOpen.Entry(url: URL(filePath: "/" + $0), path: $0) }
        XCTAssertEqual(QuickOpen.filter(entries, by: "cats").map(\.path), ["notes/x/cats.md", "notes/cats/weights.md"])
        XCTAssertEqual(QuickOpen.filter(entries, by: "CATS wei").map(\.path), ["notes/cats/weights.md"])
        XCTAssertEqual(QuickOpen.filter(entries, by: "").count, 4)
    }

    func testSettingsSurviveAndBrokenOnesAreLeftAlone() throws {
        let url = folder.appending(path: "sub/settings.json")
        let store = SettingsStore(url: url)
        store.update { $0.folders = ["/a", "/b"]; $0.theme = .dark; $0.automaticUpdates = false }
        XCTAssertEqual(SettingsStore(url: url).values, store.values)

        try Data(#"{"fontSize": 200, "unknown": 1}"#.utf8).write(to: url)
        XCTAssertEqual(SettingsStore(url: url).values.fontSize, 40)
        XCTAssertTrue(SettingsStore(url: url).values.automaticUpdates)

        try Data("{ broken".utf8).write(to: url)
        let broken = SettingsStore(url: url)
        XCTAssertNotNil(broken.problem)
        broken.update { $0.theme = .light }
        XCTAssertEqual(try text(url), "{ broken")
    }

    func testRenamedFoldersMoveTheOpenNote() {
        let old = URL(filePath: "/a/b"), new = URL(filePath: "/a/c")
        XCTAssertEqual(URL(filePath: "/a/b/n.md").replacing(old, with: new)?.path, "/a/c/n.md")
        XCTAssertNil(URL(filePath: "/a/bb/n.md").replacing(old, with: new))
    }
}
