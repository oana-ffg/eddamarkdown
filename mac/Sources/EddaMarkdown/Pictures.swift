import AppKit
import CEdda
import ImageIO

/// Local images, each drawn below the line that mentions it.
final class Pictures {
    struct Picture {
        var url: URL
        var size: NSSize
        var space: CGFloat { size.height + 2 * Pictures.gap }
    }

    static let gap: CGFloat = 6
    /// The document's folder, where relative paths start.
    var folder: URL?
    var projects: [URL] = []
    private var lines: [Int: Picture] = [:]
    private var sizes: [URL: NSSize?] = [:]
    private let images = NSCache<NSURL, NSImage>()

    init() { images.totalCostLimit = 32 << 20 }

    func on(line: Int) -> Picture? { lines[line] }

    /// Reads image sizes again, for example after another document was opened.
    func forget() {
        lines = [:]
        sizes = [:]
        images.removeAllObjects()
    }

    func update(_ analysis: Analysis, in text: NSString, width: CGFloat) {
        lines = [:]
        for span in analysis.spans where span.type == EDDA_IMAGE {
            let line = text.lineRange(for: span.range).location
            guard lines[line] == nil, case .file(let url) = Link(analysis.destination(of: span), from: folder),
                  let size = size(of: url), size.width > 0 else { continue }
            let scale = min(1, max(1, width) / size.width)
            lines[line] = Picture(url: url, size: NSSize(width: size.width * scale, height: size.height * scale))
        }
    }

    /// A document from somebody else must not make the app read whatever it names, such as a
    /// network drive. So a picture has to be a normal file in the document's or a project folder.
    private func isAllowed(_ url: URL) -> Bool {
        let places = projects + (folder.map { [$0] } ?? [])
        func isInside(_ url: URL, _ places: [URL]) -> Bool {
            places.contains { url.replacing($0, with: $0) != nil }
        }
        guard isInside(url, places) else { return false }
        let real = url.resolvingSymlinksInPath()
        return isInside(real, places.map { $0.resolvingSymlinksInPath() })
            && (try? real.resourceValues(forKeys: [.isRegularFileKey]))?.isRegularFile == true
    }

    private func size(of url: URL) -> NSSize? {
        if let known = sizes[url] { return known }
        let source = isAllowed(url) ? CGImageSourceCreateWithURL(url as CFURL, nil) : nil
        let details = source.flatMap { CGImageSourceCopyPropertiesAtIndex($0, 0, nil) as? [CFString: Any] }
        var size: NSSize?
        if let width = details?[kCGImagePropertyPixelWidth] as? CGFloat,
           let height = details?[kCGImagePropertyPixelHeight] as? CGFloat {
            // Orientations 5 to 8 are rotated by 90 degrees.
            let sideways = (details?[kCGImagePropertyOrientation] as? Int ?? 1) > 4
            size = sideways ? NSSize(width: height, height: width) : NSSize(width: width, height: height)
        }
        sizes[url] = .some(size)
        return size
    }

    func draw(_ picture: Picture, at origin: NSPoint) {
        guard let image = image(picture) else { return }
        image.draw(
            in: NSRect(origin: origin, size: picture.size), from: .zero, operation: .sourceOver, fraction: 1,
            respectFlipped: true, hints: [.interpolation: NSImageInterpolation.high.rawValue])
    }

    /// Decodes only as many pixels as the screen can show.
    private func image(_ picture: Picture) -> NSImage? {
        if let image = images.object(forKey: picture.url as NSURL) { return image }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: 2 * max(picture.size.width, picture.size.height),
        ]
        guard let source = CGImageSourceCreateWithURL(picture.url as CFURL, nil),
              let pixels = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        let image = NSImage(cgImage: pixels, size: picture.size)
        images.setObject(image, forKey: picture.url as NSURL, cost: pixels.bytesPerRow * pixels.height)
        return image
    }
}
