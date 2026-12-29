import CEdda
import Foundation

/// The Markdown structure of a document, as ranges into its source.
struct Analysis {
    var spans: [EddaSpan] = []
    private var strings: [UInt16] = []

    init() {}

    init(of text: NSString) {
        var units = [UInt16](repeating: 0, count: text.length)
        text.getCharacters(&units, range: NSRange(location: 0, length: text.length))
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

enum FileFailure: LocalizedError, Equatable {
    /// Another program changed the file, and nothing was written.
    case changed(String)
    case other(String)

    var errorDescription: String? {
        switch self {
        case .changed(let message), .other(let message): message
        }
    }
}

/// A document's text and what is needed to save it without losing anything.
struct FileContent {
    var text: String
    var bom = false
    /// Identifies the bytes on disk. `nil` until the file exists.
    var stamp: UInt64?

    init(text: String) { self.text = text }

    init(reading url: URL) throws {
        var document = EddaDocument()
        var message = EddaText()
        let status = edda_read(url.path, &document, &message)
        try Self.check(status, message)
        text = Self.take(document.text)
        bom = document.bom
        stamp = document.stamp
    }

    mutating func write(to url: URL) throws {
        let units = Array(text.utf16)
        var message = EddaText()
        var saved: UInt64 = 0
        let status = if var stamp {
            edda_write(url.path, units, units.count, bom, &stamp, &saved, &message)
        } else {
            edda_write(url.path, units, units.count, bom, nil, &saved, &message)
        }
        try Self.check(status, message)
        stamp = saved
    }

    private static func check(_ status: Int32, _ message: EddaText) throws {
        switch Int(status) {
        case EDDA_OK: return
        case EDDA_CHANGED: throw FileFailure.changed(take(message))
        default: throw FileFailure.other(take(message))
        }
    }

    private static func take(_ text: EddaText) -> String {
        defer { edda_text_free(text) }
        return String(decoding: UnsafeBufferPointer(start: text.data, count: text.length), as: UTF16.self)
    }
}
