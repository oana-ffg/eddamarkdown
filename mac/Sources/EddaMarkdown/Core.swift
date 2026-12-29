import CEdda
import Foundation

/// The Markdown structure of a document, as ranges into its source.
struct Analysis {
    var spans: [EddaSpan] = []
    private var strings: [UInt16] = []

    init() {}

    init(of text: NSString) {
        let units = text.units
        var result = EddaAnalysis()
        guard edda_analyze(units, units.count, &result) == EDDA_OK else {
            // Only a bug in the core gets here. The text stays editable, without styling.
            NSLog("EddaMarkdown: the document could not be analyzed")
            return
        }
        spans = Array(UnsafeBufferPointer(start: result.spans, count: result.count))
        strings = Array(UnsafeBufferPointer(start: result.strings.data, count: result.strings.length))
        edda_analysis_free(result)
    }

    /// Where a link or image points.
    func destination(of span: EddaSpan) -> String {
        String(decoding: strings[Int(span.a)..<Int(span.a + span.b)], as: UTF16.self)
    }
}

extension EddaSpan {
    var range: NSRange { NSRange(location: Int(start), length: Int(end - start)) }
    var type: Int { Int(kind) }
}

enum FileFailure: LocalizedError {
    /// The file is not the expected version, or exists already. Nothing was written.
    case changed(String)
    /// The file or its folder does not exist.
    case missing(String)
    /// Another program saved at the same moment. The message says where its version is now.
    case rescued(String)
    case other(String)

    var errorDescription: String? {
        switch self {
        case .changed(let message), .missing(let message), .rescued(let message), .other(let message): message
        }
    }
}

/// What a file holds, and the stamp that identifies exactly those bytes.
struct FileContent {
    let text: String
    let bom: Bool
    let stamp: UInt64

    init(reading url: URL) throws {
        var document = EddaDocument()
        var message = EddaText()
        let status = edda_read(url.path, &document, &message)
        try Self.check(status, message)
        text = Self.take(document.text)
        bom = document.bom
        stamp = document.stamp
    }

    /// Whether writing this text would lead to the same bytes. Comparing the parts is not enough, because
    /// a U+FEFF at the start of a text reads as a byte order mark the next time.
    func matches(_ text: NSString, bom: Bool) -> Bool {
        (self.bom || !bom) && ((self.bom && !bom ? "\u{FEFF}" + self.text : self.text) as NSString).isEqual(text)
    }

    /// Replaces the version with this stamp and returns the new stamp. Without a stamp, the file must not exist.
    /// Takes an `NSString` because Swift's own strings silently replace broken characters.
    static func write(_ text: NSString, bom: Bool = false, to url: URL, replacing stamp: UInt64?) throws -> UInt64 {
        let units = text.units
        var message = EddaText()
        var saved: UInt64 = 0
        let status = if var stamp {
            edda_write(url.path, units, units.count, bom, &stamp, &saved, &message)
        } else {
            edda_write(url.path, units, units.count, bom, nil, &saved, &message)
        }
        try check(status, message)
        return saved
    }

    private static func check(_ status: Int32, _ message: EddaText) throws {
        switch Int(status) {
        case EDDA_OK: return
        case EDDA_CHANGED: throw FileFailure.changed(take(message))
        case EDDA_MISSING: throw FileFailure.missing(take(message))
        case EDDA_RESCUED: throw FileFailure.rescued(take(message))
        default: throw FileFailure.other(take(message))
        }
    }

    private static func take(_ text: EddaText) -> String {
        defer { edda_text_free(text) }
        return String(decoding: UnsafeBufferPointer(start: text.data, count: text.length), as: UTF16.self)
    }
}

private extension NSString {
    var units: [UInt16] {
        var units = [UInt16](repeating: 0, count: length)
        getCharacters(&units, range: NSRange(location: 0, length: length))
        return units
    }
}
