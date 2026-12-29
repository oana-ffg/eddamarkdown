import XCTest
@testable import EddaMarkdown

final class FileTests: XCTestCase {
    private var folder: URL!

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
        let note = NoteController(editor: EditorView.make())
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
        XCTAssertEqual(note.state, .edited)
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url).unicodeScalars.map(\.value), "\u{FEFF}x# One  \r\ntwo\n\n\tthree 🐈 ".unicodeScalars.map(\.value))
    }

    func testEditsAreSavedByThemselves() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        let saved = expectation(for: NSPredicate { _, _ in note.state == .saved }, evaluatedWith: nil)
        wait(for: [saved], timeout: 4)
        XCTAssertEqual(try text(url), "xone")
    }

    func testAnotherProgramsChangeIsLoadedWhenNothingIsUnsaved() throws {
        let (note, url) = try opened("one")
        _ = try file("note.md", "one and two")
        note.checkDisk()
        XCTAssertEqual(note.editor.string, "one and two")
        XCTAssertEqual(note.state, .saved)
        type("x", into: note)
        XCTAssertTrue(note.save())
        XCTAssertEqual(try text(url), "xone and two")
    }

    func testConflictsWriteNothingUntilDecided() throws {
        let (note, url) = try opened("one")
        type("mine ", into: note)
        _ = try file("note.md", "theirs")
        XCTAssertFalse(note.save())
        XCTAssertEqual(note.state, .conflict)
        type("more ", into: note)
        XCTAssertFalse(note.save())
        XCTAssertEqual(try text(url), "theirs")
        note.keepMine()
        XCTAssertEqual(note.state, .saved)
        XCTAssertEqual(try text(url), "mine more one")
    }

    func testConflictsCanTakeTheirsOrSaveACopy() throws {
        let (note, url) = try opened("one")
        type("mine ", into: note)
        _ = try file("note.md", "theirs")
        note.checkDisk()
        XCTAssertEqual(note.state, .conflict)
        note.saveCopy()
        XCTAssertEqual(note.state, .saved)
        XCTAssertEqual(note.url?.lastPathComponent, "note (my version).md")
        XCTAssertEqual(try text(note.url!), "mine one")
        XCTAssertEqual(try text(url), "theirs")

        try note.open(url)
        type("mine ", into: note)
        _ = try file("note.md", "theirs again")
        note.checkDisk()
        note.loadTheirs()
        XCTAssertEqual(note.editor.string, "theirs again")
        XCTAssertEqual(note.state, .saved)
    }

    func testADeletedFileIsNotRecreatedWithoutAsking() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        try FileManager.default.removeItem(at: url)
        XCTAssertFalse(note.save())
        XCTAssertEqual(note.state, .missing)
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))
        note.keepMine()
        XCTAssertEqual(try text(url), "xone")
    }

    func testAFailedSaveKeepsTheTextAndCanBeRepeated() throws {
        let (note, url) = try opened("one")
        type("x", into: note)
        try FileManager.default.setAttributes([.posixPermissions: 0o500], ofItemAtPath: folder.path)
        XCTAssertFalse(note.save())
        guard case .failed = note.state else { return XCTFail("\(note.state)") }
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
        store.update { $0.folders = ["/a", "/b"]; $0.theme = .dark }
        XCTAssertEqual(SettingsStore(url: url).values, store.values)

        try Data(#"{"fontSize": 200, "unknown": 1}"#.utf8).write(to: url)
        XCTAssertEqual(SettingsStore(url: url).values.fontSize, 40)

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
