<p align="center">
  <img src="assets/AppIcon.png" width="140" alt="The EddaMarkdown icon: a pale runestone with an M carved into it, on a dark red tile">
</p>

<h1 align="center">EddaMarkdown</h1>

<p align="center">
  <strong>A small, native Markdown editor for macOS and Windows.</strong>
</p>

<p align="center">
  <a href="https://github.com/oana-ffg/eddamarkdown/releases/latest"><img src="https://img.shields.io/github/v/release/oana-ffg/eddamarkdown?color=7a2f28" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/oana-ffg/eddamarkdown?color=7a2f28" alt="MIT license"></a>
  <img src="https://img.shields.io/badge/platforms-macOS%20%7C%20Windows-7a2f28" alt="macOS and Windows">
  <img src="https://img.shields.io/badge/installed-under%205%20MB-7a2f28" alt="Under 5 MB installed">
</p>

<p align="center">
  <img src="docs/screenshots/editor-dark.png" width="900" alt="EddaMarkdown in dark mode: a folder sidebar, and a note with checkboxes, a table and a quote, all shown formatted">
</p>

## Why

Many Markdown editors bring a whole web browser along to show you a text file. That costs hundreds of megabytes, on disk and in memory. EddaMarkdown uses the windows and text that your system already has.

Open your folders, click a note, type. Formatting shows as you write, and the Markdown symbols appear only on the line you are editing.

> The Eddas are the medieval Icelandic books that kept the Norse myths. This one keeps your notes, and leaves them as plain files.

## A quick tour

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/table-source.png" alt="The same note with the cursor in the table, which now shows its Markdown source"></td>
    <td width="50%"><img src="docs/screenshots/editor-light.png" alt="The same note in light mode, with the table drawn as a grid"></td>
  </tr>
  <tr>
    <td><strong>Tables show as tables.</strong> Click one to edit its Markdown, and click away to see the grid again.</td>
    <td><strong>Dark, light, or like the system.</strong> Choose it in Settings, together with the text size.</td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/quick-open.png" alt="The quick-open box listing notes whose name matches what was typed"></td>
    <td><img src="docs/screenshots/windows.png" alt="The same note in EddaMarkdown on Windows"></td>
  </tr>
  <tr>
    <td><strong>Jump to any note.</strong> Press ⌘P or Ctrl+P and type part of its name.</td>
    <td><strong>At home on Windows, too.</strong> Both apps are native and share one small core.</td>
  </tr>
</table>

## Features

- **Small.** It takes less than 5 MB on disk and less than 80 MB of memory with a 300 KB note open.
- **Your folders, ready at startup.** Choose one or more folders in Settings. They stay ordinary folders with ordinary files.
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
