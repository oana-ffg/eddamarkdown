import AppKit
import CEdda

/// Turns analysis spans into text attributes, for the document and for table cells.
struct Styler {
    var theme: Theme

    /// `offset` is where `text` starts in the document that the spans describe.
    func apply(_ spans: some Sequence<EddaSpan>, to text: NSMutableAttributedString, in limit: NSRange, offset: Int = 0) {
        for span in spans {
            var range = span.range
            range.location -= offset
            guard let range = range.intersection(limit), range.length > 0 else { continue }
            style(span, range, text)
        }
    }

    private func style(_ span: EddaSpan, _ range: NSRange, _ text: NSMutableAttributedString) {
        let dimmed = NSColor.secondaryLabelColor
        switch span.type {
        case EDDA_HEADING:
            text.addAttribute(.font, value: theme.heading(span.a), range: range)
        case EDDA_STRONG:
            add(.boldFontMask, range, text)
        case EDDA_EMPHASIS:
            add(.italicFontMask, range, text)
        case EDDA_STRIKETHROUGH:
            text.addAttribute(.strikethroughStyle, value: NSUnderlineStyle.single.rawValue, range: range)
        case EDDA_CODE:
            text.addAttributes([.font: theme.code, .backgroundColor: Theme.codeBackground], range: range)
        case EDDA_CODE_BLOCK, EDDA_TABLE:
            text.addAttribute(.font, value: theme.code, range: range)
        case EDDA_FRONTMATTER:
            text.addAttributes([.font: theme.code, .foregroundColor: dimmed], range: range)
        case EDDA_LINK, EDDA_IMAGE:
            text.addAttribute(.foregroundColor, value: NSColor.linkColor, range: range)
        case EDDA_MARKER, EDDA_QUOTE_MARKER, EDDA_LIST_MARKER, EDDA_RULE:
            text.addAttribute(.foregroundColor, value: dimmed, range: range)
        default:
            break
        }
    }

    private func add(_ trait: NSFontTraitMask, _ range: NSRange, _ text: NSMutableAttributedString) {
        text.enumerateAttribute(.font, in: range) { font, part, _ in
            guard let font = font as? NSFont else { return }
            text.addAttribute(.font, value: NSFontManager.shared.convert(font, toHaveTrait: trait), range: part)
        }
    }
}
