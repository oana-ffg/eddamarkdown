import AppKit

final class AppDelegate: NSObject, NSApplicationDelegate {
    private let settings = SettingsStore()
    private lazy var main = MainWindow(settings: settings)
    private lazy var updates = Updates(settings: settings) { [main] in main.warn($0) }
    private var settingsWindow: SettingsWindow?
    private var reportWindow: ReportWindow?

    func applicationWillFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = makeMenu()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        main.showWindow(nil)
        updates.start()
    }

    /// Files open, and folders join the sidebar.
    func application(_ application: NSApplication, open urls: [URL]) {
        main.showWindow(nil)
        // Not while a question is on screen, because that is about the note that is open now.
        RunLoop.main.perform(inModes: [.default]) { [main] in
            for url in urls {
                if url.hasDirectoryPath { main.addFolder(url) } else { main.open(url) }
            }
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        main.showWindow(nil)
        return true
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        main.leaveNote() ? .terminateNow : .terminateCancel
    }

    func applicationSupportsSecureRestorableState(_ app: NSApplication) -> Bool { true }

    @objc private func showSettings() {
        let window = settingsWindow ?? SettingsWindow(settings: settings, updates: updates) { [main] in main.chooseFolder(nil) }
        settingsWindow = window
        window.refresh()
        window.showWindow(nil)
    }

    @objc private func checkForUpdates() { updates.check() }

    @objc func showReport() {
        // A report that was sent is done, and closing the window discards it.
        let window = if let reportWindow, reportWindow.window!.isVisible { reportWindow } else { ReportWindow() }
        reportWindow = window
        window.showWindow(nil)
    }

    @objc private func showWebsite() {
        NSWorkspace.shared.open(URL(string: "https://github.com/oana-ffg/eddamarkdown")!)
    }

    // MARK: Menu

    private func makeMenu() -> NSMenu {
        let bar = NSMenu()
        func menu(_ title: String, _ items: [NSMenuItem]) -> NSMenu {
            let menu = NSMenu(title: title)
            menu.items = items
            let item = NSMenuItem()
            item.submenu = menu
            bar.addItem(item)
            return menu
        }
        func item(_ title: String, _ action: Selector, _ key: String = "", _ modifiers: NSEvent.ModifierFlags = .command) -> NSMenuItem {
            let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
            item.keyEquivalentModifierMask = modifiers
            return item
        }
        /// A command for the main window that also works while no text has the focus.
        func command(_ title: String, _ action: Selector, _ key: String, _ modifiers: NSEvent.ModifierFlags = .command) -> NSMenuItem {
            let item = item(title, action, key, modifiers)
            item.target = main
            return item
        }
        let separator = NSMenuItem.separator

        _ = menu("EddaMarkdown", [
            item("About EddaMarkdown", #selector(NSApplication.orderFrontStandardAboutPanel(_:))),
            item("Check for Updates…", #selector(checkForUpdates)), separator(),
            item("Settings…", #selector(showSettings), ","), separator(),
            item("Hide EddaMarkdown", #selector(NSApplication.hide), "h"),
            item("Hide Others", #selector(NSApplication.hideOtherApplications), "h", [.command, .option]),
            item("Show All", #selector(NSApplication.unhideAllApplications)), separator(),
            item("Quit EddaMarkdown", #selector(NSApplication.terminate), "q"),
        ])
        _ = menu("File", [
            command("New Note", #selector(MainWindow.newDocument), "n"),
            command("Find Note by Name…", #selector(MainWindow.showQuickOpen), "p"),
            command("Add Folder…", #selector(MainWindow.chooseFolder), "o"), separator(),
            item("Close", #selector(NSWindow.performClose), "w"),
            command("Save", #selector(MainWindow.saveDocument), "s"),
        ])
        func find(_ title: String, _ key: String, _ action: NSTextFinder.Action, _ modifiers: NSEvent.ModifierFlags = .command) -> NSMenuItem {
            let item = item(title, #selector(NSTextView.performTextFinderAction), key, modifiers)
            item.tag = action.rawValue
            return item
        }
        _ = menu("Edit", [
            item("Undo", Selector(("undo:")), "z"), item("Redo", Selector(("redo:")), "z", [.command, .shift]), separator(),
            item("Cut", #selector(NSText.cut), "x"), item("Copy", #selector(NSText.copy), "c"),
            item("Paste", #selector(NSText.paste), "v"), item("Select All", #selector(NSText.selectAll), "a"), separator(),
            find("Find…", "f", .showFindInterface), find("Find and Replace…", "f", .showReplaceInterface, [.command, .option]),
            find("Find Next", "g", .nextMatch), find("Find Previous", "g", .previousMatch, [.command, .shift]), separator(),
            item("Check Spelling While Typing", #selector(NSTextView.toggleContinuousSpellChecking)),
        ])
        _ = menu("Format", [
            item("Bold", #selector(EditorView.toggleBold), "b"), item("Italic", #selector(EditorView.toggleItalic), "i"),
            item("Link", #selector(EditorView.insertLink), "k"), separator(),
            command("Bigger Text", #selector(MainWindow.biggerText), "+"),
            command("Smaller Text", #selector(MainWindow.smallerText), "-"),
        ])
        _ = menu("View", [
            item("Show or Hide Sidebar", #selector(NSSplitViewController.toggleSidebar), "s", [.command, .control]),
            item("Full Screen", #selector(NSWindow.toggleFullScreen), "f", [.command, .control]),
        ])
        NSApp.windowsMenu = menu("Window", [
            item("Minimize", #selector(NSWindow.performMiniaturize), "m"), item("Zoom", #selector(NSWindow.performZoom)),
        ])
        NSApp.helpMenu = menu("Help", [
            item("Report Issue…", #selector(showReport)), item("EddaMarkdown on GitHub", #selector(showWebsite)),
        ])
        return bar
    }
}
