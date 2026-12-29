import Foundation

/// A file or folder in the sidebar. Folders know their contents only while they are expanded.
final class FolderNode {
    static let documentTypes: Set<String> = ["md", "markdown", "mdown", "mkd", "txt"]

    let url: URL
    let isFolder: Bool
    private(set) var children: [FolderNode]?

    init(_ url: URL, isFolder: Bool) {
        self.url = url
        self.isFolder = isFolder
    }

    var name: String { url.lastPathComponent }
    var isAvailable: Bool { FileManager.default.fileExists(atPath: url.path) }

    /// Reads the contents from disk. Known entries keep their identity, so the sidebar keeps their state.
    func load() throws {
        let known = Dictionary(uniqueKeysWithValues: (children ?? []).map { ($0.url, $0) })
        children = try Self.contents(of: url).map { entry in
            if let node = known[entry.url], node.isFolder == entry.isFolder { return node }
            return FolderNode(entry.url, isFolder: entry.isFolder)
        }
    }

    func unload() { children = nil }

    /// Subfolders first, then documents, in Finder's order.
    static func contents(of folder: URL) throws -> [(url: URL, isFolder: Bool)] {
        try FileManager.default.contentsOfDirectory(
            at: folder, includingPropertiesForKeys: [.isDirectoryKey, .isPackageKey], options: [.skipsHiddenFiles]
        ).compactMap { url -> (url: URL, isFolder: Bool)? in
            // For a link, these describe the link itself, so links to folders are left out.
            let values = try url.resourceValues(forKeys: [.isDirectoryKey, .isPackageKey])
            let isFolder = values.isDirectory == true && values.isPackage != true
            return isFolder || documentTypes.contains(url.pathExtension.lowercased()) ? (url.standardizedFileURL, isFolder) : nil
        }.sorted {
            $0.isFolder != $1.isFolder
                ? $0.isFolder
                : $0.url.lastPathComponent.localizedStandardCompare($1.url.lastPathComponent) == .orderedAscending
        }
    }
}
