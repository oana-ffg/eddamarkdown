import Foundation

/// Where a link in a document leads.
enum Link: Equatable {
    case web(URL)
    case file(URL)

    /// Understands web and mail addresses, and paths relative to the document's folder.
    init?(_ destination: String, from folder: URL?) {
        if let url = URL(string: destination), let scheme = url.scheme?.lowercased() {
            guard ["http", "https", "mailto"].contains(scheme) else { return nil }
            self = .web(url)
            return
        }
        // A link to a heading in another document still opens that document.
        let path = destination.prefix { $0 != "#" }
        guard let folder, !path.isEmpty else { return nil }
        let decoded = path.removingPercentEncoding ?? String(path)
        self = .file(URL(filePath: decoded, relativeTo: folder).standardizedFileURL)
    }
}
