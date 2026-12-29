import AppKit

/// Fonts, colors and measures. The colors follow light and dark mode by themselves.
struct Theme: Equatable {
    var size: CGFloat = 15

    static let codeBackground = NSColor(name: nil) { appearance in
        let isDark = appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        return isDark ? NSColor(white: 1, alpha: 0.08) : NSColor(white: 0, alpha: 0.05)
    }
    static let line = NSColor.separatorColor
    static let quoteIndent: CGFloat = 16
    static let codeIndent: CGFloat = 10
    /// Added to each space before a list marker, so nesting is easy to see.
    static let nestingKern: CGFloat = 8
    static let maximumTextWidth: CGFloat = 820

    var body: NSFont { .systemFont(ofSize: size) }
    var code: NSFont { .monospacedSystemFont(ofSize: size * 0.9, weight: .regular) }

    var checkboxSize: CGFloat { size * 1.1 }

    func heading(_ level: UInt32) -> NSFont {
        let scales: [CGFloat] = [1.7, 1.45, 1.25, 1.12, 1.0, 1.0]
        return .systemFont(ofSize: (size * scales[Int(level) - 1]).rounded(), weight: .bold)
    }

    var paragraph: NSMutableParagraphStyle {
        let style = NSMutableParagraphStyle()
        style.lineSpacing = (size * 0.3).rounded()
        return style
    }

    var attributes: [NSAttributedString.Key: Any] {
        [.font: body, .foregroundColor: NSColor.labelColor, .paragraphStyle: paragraph]
    }
}
