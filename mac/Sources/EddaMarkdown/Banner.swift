import AppKit

/// A message above the document that stays until the problem is solved.
final class Banner: NSView {
    struct Action {
        var title: String
        var run: () -> Void
    }

    private let label = NSTextField(wrappingLabelWithString: "")
    private let buttons = NSStackView()
    private var actions: [Action] = []

    init() {
        super.init(frame: .zero)
        label.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        label.isSelectable = true
        let stack = NSStackView(views: [label, buttons])
        stack.spacing = 16
        stack.edgeInsets = NSEdgeInsets(top: 10, left: 16, bottom: 10, right: 16)
        stack.translatesAutoresizingMaskIntoConstraints = false
        addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: leadingAnchor), stack.trailingAnchor.constraint(equalTo: trailingAnchor),
            stack.topAnchor.constraint(equalTo: topAnchor), stack.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        isHidden = true
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.systemOrange.withAlphaComponent(0.2).setFill()
        bounds.fill(using: .sourceOver)
    }

    func show(_ message: String, _ actions: [Action]) {
        label.stringValue = message
        self.actions = actions
        buttons.setViews(actions.enumerated().map { index, action in
            let button = NSButton(title: action.title, target: self, action: #selector(press))
            button.tag = index
            return button
        }, in: .trailing)
        isHidden = false
    }

    @objc private func press(_ button: NSButton) { actions[button.tag].run() }
}
