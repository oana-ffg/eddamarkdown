import CoreServices
import Foundation

/// Reports folders in which something changed.
final class FolderWatcher {
    enum Changes {
        case folders(Set<String>)
        /// The system lost track of what changed.
        case unknown

        func contain(_ path: String) -> Bool {
            switch self {
            case .folders(let folders): folders.contains(path)
            case .unknown: true
            }
        }
    }

    private static let lostTrack = kFSEventStreamEventFlagMustScanSubDirs | kFSEventStreamEventFlagUserDropped
        | kFSEventStreamEventFlagKernelDropped | kFSEventStreamEventFlagRootChanged
    private var stream: FSEventStreamRef?
    private let onChange: (Changes) -> Void

    init(onChange: @escaping (Changes) -> Void) { self.onChange = onChange }

    /// Watches these folders instead of the earlier ones. Returns whether that works.
    func watch(_ folders: Set<String>) -> Bool {
        stop()
        guard !folders.isEmpty else { return true }
        var context = FSEventStreamContext()
        context.info = Unmanaged.passUnretained(self).toOpaque()
        let callback: FSEventStreamCallback = { _, info, count, paths, flags, _ in
            guard let info, let paths = unsafeBitCast(paths, to: NSArray.self) as? [String] else { return }
            let watcher = Unmanaged<FolderWatcher>.fromOpaque(info).takeUnretainedValue()
            let lostTrack = UnsafeBufferPointer(start: flags, count: count).contains { Int($0) & FolderWatcher.lostTrack != 0 }
            watcher.onChange(lostTrack ? .unknown : .folders(Set(paths.map { URL(filePath: $0).standardizedFileURL.path })))
        }
        let flags = kFSEventStreamCreateFlagUseCFTypes | kFSEventStreamCreateFlagWatchRoot
        stream = FSEventStreamCreate(
            nil, callback, &context, Array(folders) as CFArray, FSEventStreamEventId(kFSEventStreamEventIdSinceNow),
            0.5, FSEventStreamCreateFlags(flags))
        guard let stream else { return false }
        FSEventStreamSetDispatchQueue(stream, .main)
        return FSEventStreamStart(stream)
    }

    private func stop() {
        guard let stream else { return }
        FSEventStreamStop(stream)
        FSEventStreamInvalidate(stream)
        FSEventStreamRelease(stream)
        self.stream = nil
    }

    deinit { stop() }
}
