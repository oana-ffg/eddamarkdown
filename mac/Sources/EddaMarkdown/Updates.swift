import Sparkle

/// Finds new versions with Sparkle, which checks their signature and installs them when the app quits.
final class Updates: NSObject, SPUUpdaterDelegate {
    private let settings: SettingsStore
    private let onFailure: (String) -> Void
    private lazy var controller = SPUStandardUpdaterController(
        startingUpdater: false, updaterDelegate: self, userDriverDelegate: nil)
    private var observation: NSKeyValueObservation?

    init(settings: SettingsStore, onFailure: @escaping (String) -> Void) {
        self.settings = settings
        self.onFailure = onFailure
    }

    /// Looking for updates and downloading them is one choice here, and the settings file has it.
    var isAutomatic: Bool {
        get { settings.values.automaticUpdates }
        set {
            settings.update { $0.automaticUpdates = newValue }
            apply()
        }
    }

    func start() {
        apply()
        // Sparkle's own window has a checkbox for this, too.
        observation = controller.updater.observe(\.automaticallyDownloadsUpdates, options: .new) { [weak self] _, change in
            guard let value = change.newValue else { return }
            DispatchQueue.main.async { self?.isAutomatic = value }
        }
        do {
            try controller.updater.start()
        } catch {
            onFailure("Updates do not work. \(error.localizedDescription)")
        }
    }

    /// Sparkle shows the result.
    func check() { controller.checkForUpdates(nil) }

    private func apply() {
        let updater = controller.updater
        if updater.automaticallyChecksForUpdates != isAutomatic { updater.automaticallyChecksForUpdates = isAutomatic }
        if updater.automaticallyDownloadsUpdates != isAutomatic { updater.automaticallyDownloadsUpdates = isAutomatic }
    }

    func updater(_ updater: SPUUpdater, didFinishUpdateCycleFor check: SPUUpdateCheck, error: Error?) {
        // Sparkle explains problems itself after a check that the user asked for.
        if check == .updatesInBackground, let error, Self.isFailure(error as NSError) {
            onFailure("The update failed. \(error.localizedDescription)")
        }
    }

    /// Having no update or no connection happens all the time.
    static func isFailure(_ error: NSError) -> Bool {
        let normal: [SUError] = [.noUpdateError, .installationCanceledError, .downloadError]
        return error.domain != SUSparkleErrorDomain || !normal.contains { Int($0.rawValue) == error.code }
    }
}
