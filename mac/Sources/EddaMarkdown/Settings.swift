import AppKit

enum Appearance: String, Codable, CaseIterable {
    case system, dark, light

    var appearance: NSAppearance? {
        switch self {
        case .system: nil
        case .dark: NSAppearance(named: .darkAqua)
        case .light: NSAppearance(named: .aqua)
        }
    }
}

struct Settings: Codable, Equatable {
    var folders: [String] = []
    var theme = Appearance.system
    var fontSize: Double = 15
    var reopenLast = true
    var automaticUpdates = true
    var lastFile: String?

    init() {}

    /// Missing keys get their defaults, so older and hand-written files keep working.
    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        folders = try values.decodeIfPresent([String].self, forKey: .folders) ?? folders
        theme = try values.decodeIfPresent(Appearance.self, forKey: .theme) ?? theme
        fontSize = min(40, max(9, try values.decodeIfPresent(Double.self, forKey: .fontSize) ?? fontSize))
        reopenLast = try values.decodeIfPresent(Bool.self, forKey: .reopenLast) ?? reopenLast
        automaticUpdates = try values.decodeIfPresent(Bool.self, forKey: .automaticUpdates) ?? automaticUpdates
        lastFile = try values.decodeIfPresent(String.self, forKey: .lastFile)
    }
}

/// Keeps the settings file in step with `values`.
final class SettingsStore {
    let url: URL
    private(set) var values = Settings()
    /// Why the file could not be read. While set, nothing is saved over it.
    private(set) var problem: String?
    var onChange: (_ old: Settings) -> Void = { _ in }
    var onFailure: (String) -> Void = { _ in }

    /// `EDDA_SETTINGS` replaces the location, for tests.
    static var defaultURL: URL {
        if let path = ProcessInfo.processInfo.environment["EDDA_SETTINGS"] { return URL(filePath: path) }
        return URL.applicationSupportDirectory.appending(path: "EddaMarkdown/settings.json")
    }

    init(url: URL = SettingsStore.defaultURL) {
        self.url = url
        guard FileManager.default.fileExists(atPath: url.path) else { return }
        do {
            values = try JSONDecoder().decode(Settings.self, from: Data(contentsOf: url))
        } catch {
            problem = "The settings could not be read, so the defaults are used and nothing is saved over them. "
                + "Fix or remove \(url.path) and start the app again. (\(error.localizedDescription))"
        }
    }

    func update(_ change: (inout Settings) -> Void) {
        let old = values
        change(&values)
        guard values != old else { return }
        onChange(old)
        guard problem == nil else { return }
        do {
            try FileManager.default.createDirectory(
                at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
            try encoder.encode(values).write(to: url, options: .atomic)
        } catch {
            onFailure("The settings could not be saved. \(error.localizedDescription)")
        }
    }
}
