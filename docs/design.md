# How EddaMarkdown works

EddaMarkdown is a small Markdown editor for macOS and Windows. Low disk use and low memory use come before features. Each app uses its platform's own text editor and windows, with no web view. `core/` holds what must behave the same on both: Markdown analysis and file access.

## Window

- One window: a folder sidebar on the left and one open document on the right.
- The sidebar shows each project folder as a top-level row, with subfolders first and then files, sorted the way the system's file manager sorts them. A folder's contents are read when it is expanded and dropped when it is collapsed.
- It lists Markdown files (`md`, `markdown`, `mdown`, `mkd`) and `txt` files. It skips hidden entries and does not follow links to folders.
- The sidebar follows changes other programs make on disk, for expanded folders only.
- The sidebar's context menu creates a note in a folder (`Untitled.md`, then `Untitled 2.md`), renames, reveals in the file manager, deletes, and removes a project folder from the list without touching its files. ⌘N / Ctrl+N creates a note in the selected folder.
- With no folder or document open, the window offers to add a folder.
- A quick-open box (⌘P / Ctrl+P) finds files by name across all project folders. It scans in the background when opened and frees the list when closed.
- The window title is the file name. An unsaved document is marked the way the platform does it.

## Settings

Stored as JSON in `~/Library/Application Support/EddaMarkdown/settings.json` or `%APPDATA%\EddaMarkdown\settings.json`:

| Key | Meaning | Default |
| --- | --- | --- |
| `folders` | Project folders to load at startup, as absolute paths | `[]` |
| `theme` | `system`, `dark` or `light` | `system` |
| `fontSize` | Body text size, in points on macOS and in 1/96 inch on Windows | `15` |
| `reopenLast` | Reopen the last document at startup | `true` |
| `automaticUpdates` | Look for a new version every day, and install it | `true` |
| `lastFile` | The last open document | none |

The app edits this file through Settings (⌘, / Ctrl+,), where folders can be added, removed and reordered. A folder that is missing at startup, such as one on an unplugged drive, stays in the list and is shown as unavailable. If the file cannot be read, the app says so, leaves it untouched and runs with defaults without saving over it.

## Editing

The document is always the real Markdown source. Styling never changes the text, the undo history or the clipboard: copying copies the source.

- `Marker` ranges are hidden unless the caret or selection touches a line they are on.
- Headings are larger and bold. Strong, emphasis, strikethrough and code are styled in place. Code uses the system's monospaced font on a subtle background that spans the full width for blocks.
- `QuoteMarker` ranges become a vertical bar per level on lines without the caret.
- Bullets are drawn as `•` and tasks as a checkbox, on lines without the caret. Clicking the checkbox toggles the one character between the brackets as a normal, undoable edit.
- Rules are drawn as a horizontal line. Frontmatter is dimmed and monospaced.
- A table is drawn as a grid in place of its source while no caret or selection touches it. Clicking a cell puts the caret in that cell's source and shows the source. Cells wrap, honour alignment, and style their inline content. The grid never makes the document scroll sideways. A table is only drawn when each of its source lines is exactly one row. Inside a quote, the grid stands beside the quote bars. A table that shares its first line with a list marker shows its source.
- An image is drawn below its source line, scaled down to fit, if it is a normal file inside the document's folder or a project folder, with links resolved. Other local files and remote images are not loaded.
- ⌘-click or Ctrl+click on a link's text opens it, also inside a drawn table. `http`, `https` and `mailto` links open in the default app. A relative link to a Markdown or text file opens in the editor. Any other local file is revealed in the file manager and never launched.
- Tab and Shift+Tab move list items one level in or out, by the width of the item's marker and its space.
- ⌘B, ⌘I and ⌘K (Ctrl on Windows) wrap the selection in `**`, `*` and a link. Return continues a list or quote, and ends it on an empty item. These commands and Tab work on one selection at a time. Find is the platform's own, and on macOS a line break typed into its replacement stays a plain one.

## Files

- The app saves by itself one second after the last edit, when the document changes, when the app loses focus and when it closes. ⌘S / Ctrl+S saves at once.
- Only the text the user typed changes. Line endings, a byte order mark, trailing spaces and the final line break stay as they were. New lines, also in pasted and dropped text, use the document's existing line ending.
- `edda_write` refuses to replace a file that another program changed. If there are no unsaved edits, the app loads the new version and keeps the caret and scroll position. If there are, it stops saving that document and asks: keep mine, load theirs, or save mine as a copy next to it. An answer only covers the version it was asked about: any other one, also the version from before the conflict, is a new conflict, and the app says so. A conflict ends with an answer that worked, or when the file has the same text as the window.
- A file that another program deleted is not created again without asking. The window offers to save it again. If it comes back as it was, saving goes on.
- A note whose file cannot be read may exist only in the window, so the app asks before it goes away.
- Text that an input method is still composing is not saved. Saving, reloading and switching wait for it or accept it first.
- A save that fails stays visible in the window until it succeeds, and the text stays in the editor. It is tried again on the next edit, and when the app loses focus. The app does not switch documents or quit over unsaved text without asking.
- A file that is not UTF-8 text is not opened, and the app says why.
- Deleting moves a file to the Trash or Recycle Bin after a confirmation. If that would lose unsaved text in the open document, the app asks about that text first.
- A save swaps the new version in and then checks that the version it replaced was the expected one. If not, it puts that version back, and if even that fails, it keeps that version in a `.edda-` folder and says where, until the user dismisses that message. File systems that cannot swap files, such as FAT, only get the check right before replacing.
- On Windows, a save fails while another program has the file open for writing, and is tried again like any other failed save. The version that was swapped out is checked for this, too. macOS offers no such protection: what a program writes there through a file that it opened before a save is lost.
- If the system loses track of changes on disk, the app looks at all expanded folders again. Folders that cannot be read or watched are reported.

## Updates

- Both apps look for a new version once a day, and on Windows also at startup. They download it, and install it after the user closes the app. They never restart by themselves. The setting only turns off looking: a version that is already downloaded is still installed.
- **Check for Updates** looks at any time. On Windows it ends the same way. On macOS, Sparkle shows what it found and also offers to install it and restart at once, which asks about unsaved text first.
- One Ed25519 key signs the updates for both, and `mac/Info.plist` has its public half. An update with a wrong signature is not installed. On macOS, Sparkle also accepts a new key if the same Apple developer signed the update. Problems are shown in the window, and an update that could not be installed after the app ended is reported at the next start. Only a missing connection is not: Settings mentions it on Windows, and a check that the user asked for on macOS.
- macOS uses [Sparkle](https://sparkle-project.org) without its services for sandboxed apps.
- Windows has its own small updater, because the usual ones are several times the size of the app. It reads `windows.json`, which has the version and the SHA-256 of the installer, and checks its signature. When the app ends, it starts the installer with `/S`, but not while Windows shuts down. The installer waits until nothing uses the app, for 20 seconds at most, and then swaps the folder as a whole. If that fails, the old version stays, and the app tries again. If the computer stops in the middle of the swap, Windows finishes it at the next sign-in. Only one setup or uninstaller runs at a time, and an update never replaces a newer version. The folder belongs to the installer, so anything else in it is removed with the old version.
- A copy on Windows in any other folder does not update itself.

## Reports

**Report Issue** sends the user's text, an optional email address, and the versions of the app and the system to a small service of the developer, which turns it into an email. The window lists exactly that. Nothing is sent without pressing Send. The service asks for a short calculation instead of an account.

## Releases

`scripts/release.py` builds a release of the current commit on the developer's Mac, in a fresh copy: a universal Mac app, signed and notarized, and an installer around the Windows app that CI built and tested from the same commit. The version is the one in `Cargo.toml`.

## Budgets

Measured with a 300 KB document open, five seconds after startup:

| | macOS | Windows |
| --- | --- | --- |
| Installed size | under 5 MB | under 5 MB |
| Memory | under 60 MB physical footprint | under 80 MB private bytes |
| Typing | under 16 ms per key | under 16 ms per key |

The Windows app targets .NET Framework 4.8, which Windows 10 and 11 include, so there is no runtime to install.
