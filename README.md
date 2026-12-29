<div align="center">
  <h1>EddaMarkdown</h1>
  <p>A small, native Markdown editor for macOS and Windows.</p>
</div>

Open your folders, click a note, type. Formatting shows as you write, and the Markdown symbols appear only on the line you are editing. Tables show as tables.

- **Small.** The Mac app takes about 1 MB on disk and uses about 35 MB of memory with a 300 KB note open. It uses the text editor built into the system, not a web browser.
- **Your folders, ready at startup.** Choose one or more folders in Settings. They stay ordinary folders with ordinary files.
- **Dark mode**, light mode, or whatever the system uses.
- **Careful with your files.** Only what you type changes: no reformatting, no added metadata. If another program changes a note while you edit it, you decide which version to keep.
- **Private.** No account, no telemetry and no network access of its own.

## Install

There is no release yet. To build it yourself, see below.

## Use

| | macOS | Windows |
| --- | --- | --- |
| Find a note by name | ⌘P | Ctrl+P |
| New note | ⌘N | Ctrl+N |
| Bold, italic, link | ⌘B, ⌘I, ⌘K | Ctrl+B, Ctrl+I, Ctrl+K |
| Follow a link | ⌘-click | Ctrl+click |
| Find in the note | ⌘F | Ctrl+F |
| Settings | ⌘, | Ctrl+, |

Notes save by themselves a second after you stop typing. Right-click in the sidebar to create, rename or delete notes. [How it works](docs/design.md) has the details, including the settings file.

## Build

You need [Rust](https://rustup.rs). Both apps share the core in `core/`, which finds the Markdown structure and reads and saves files.

**macOS 14 or newer**, with Xcode:

```sh
mac/build.sh          # builds mac/build/EddaMarkdown.app
cd mac && swift test  # after build.sh, which builds the core
```

**Windows 10 or 11**, with the [.NET SDK](https://dotnet.microsoft.com/download) 10 or newer and the Visual Studio Build Tools for C++:

```powershell
cd windows
dotnet build EddaMarkdown -c Release   # builds EddaMarkdown\bin\Release\net48\EddaMarkdown.exe
dotnet run --project Tests -c Release
```

## License

[MIT](LICENSE). The apps include the components in [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
