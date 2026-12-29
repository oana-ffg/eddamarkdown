import Sparkle

/// Finds new versions with Sparkle, which checks their signature and installs them when the app quits.
final class Updates: NSObject, SPUUpdaterDelegate {
    /// The version that Sparkle said it would install.
    private static let expected = "ExpectedVersion"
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
        reportLast()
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

    /// Sparkle shows the result, and offers to install a new version at once.
    func check() {
        if controller.updater.canCheckForUpdates {
            controller.checkForUpdates(nil)
        } else {
            onFailure("Updates are busy or not available right now. Try again in a moment.")
        }
    }

    private func apply() {
        let updater = controller.updater
        if updater.automaticallyChecksForUpdates != isAutomatic { updater.automaticallyChecksForUpdates = isAutomatic }
        if updater.automaticallyDownloadsUpdates != isAutomatic { updater.automaticallyDownloadsUpdates = isAutomatic }
    }

    func updater(_ updater: SPUUpdater, didFinishUpdateCycleFor check: SPUUpdateCheck, error: Error?) {
        // Sparkle explains problems itself after a check that the user asked for.
        if check == .updatesInBackground, let error = error as NSError?, Self.isFailure(error) {
            onFailure("The update failed. \(Self.cause(of: error).localizedDescription)")
        }
    }

    func updater(
        _ updater: SPUUpdater, willInstallUpdateOnQuit item: SUAppcastItem,
        immediateInstallationBlock install: @escaping () -> Void
    ) -> Bool {
        expect(item)
        return false
    }

    /// The user chose to install at once.
    func updater(_ updater: SPUUpdater, willInstallUpdate item: SUAppcastItem) { expect(item) }

    private func expect(_ item: SUAppcastItem) { UserDefaults.standard.set(item.versionString, forKey: Self.expected) }

    func updater(_ updater: SPUUpdater, userDidMake choice: SPUUserUpdateChoice, forUpdate item: SUAppcastItem, state: SPUUserUpdateState) {
        if choice == .skip { UserDefaults.standard.removeObject(forKey: Self.expected) }
    }

    /// Sparkle installs after the app has ended, so only the next start can tell whether that worked.
    private func reportLast() {
        guard let version = UserDefaults.standard.string(forKey: Self.expected) else { return }
        UserDefaults.standard.removeObject(forKey: Self.expected)
        if version.compare(IssueReporter.version, options: .numeric) == .orderedDescending {
            onFailure("Version \(version) could not be installed when EddaMarkdown closed.")
        }
    }

    /// Having no update or no connection happens all the time.
    static func isFailure(_ error: NSError) -> Bool {
        let normal: [SUError] = [.noUpdateError, .installationCanceledError]
        if error.domain == SUSparkleErrorDomain, normal.contains(where: { Int($0.rawValue) == error.code }) { return false }
        let cause = cause(of: error)
        // A full disk is among these, too, and is not normal.
        let isAboutFiles = URLError.downloadDecodingFailedToComplete.rawValue...URLError.cannotCreateFile.rawValue ~= cause.code
        return cause.domain != NSURLErrorDomain || isAboutFiles
    }

    /// Sparkle's own errors do not say more than that something went wrong, and may have the reason inside.
    private static func cause(of error: NSError) -> NSError {
        guard error.domain == SUSparkleErrorDomain, let inner = error.underlyingErrors.first else { return error }
        return cause(of: inner as NSError)
    }
}
