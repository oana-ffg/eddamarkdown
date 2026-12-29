<div align="center">
  <img src="assets/AppIcon.png" width="128" alt="">
  <h1>EddaMarkdown</h1>
  <p>A small, native Markdown editor for macOS and Windows.</p>
</div>

Open your folders, click a note, type. Formatting shows as you write, and the Markdown symbols appear only on the line you are editing. Tables show as tables.

- **Small.** It takes less than 5 MB on disk and less than 80 MB of memory with a 300 KB note open. It uses the system's own windows and text, not a web browser.
- **Your folders, ready at startup.** Choose one or more folders in Settings. They stay ordinary folders with ordinary files.
- **Dark mode**, light mode, or whatever the system uses.
- **Careful with your files.** Only what you type changes: no reformatting, no added metadata. If another program changes a note while you edit it, you decide which version to keep.
- **Private.** No account and no telemetry. The app goes online only to look for a new version, which you can turn off, and to send a report that you wrote.

## Install

Get the newest version from [Releases](https://github.com/oana-ffg/eddamarkdown/releases/latest).

- **macOS 14 or newer:** unzip `EddaMarkdown-mac.zip` and move the app to Applications.
- **Windows 10 or 11:** run `EddaMarkdown-…-setup.exe`. It installs for your account only and needs no administrator. It is not signed with a Windows certificate, so SmartScreen may warn about it. Choose **More info**, then **Run anyway**.

New versions download by themselves and are installed when you close the app. Settings has a switch for that.

Something wrong or missing? Choose **Report Issue…** in Settings, or open an [issue](https://github.com/oana-ffg/eddamarkdown/issues).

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
