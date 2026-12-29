import AppKit

/// Sends a report to the developer. What the user wrote stays here until it has arrived.
final class ReportWindow: NSWindowController, NSWindowDelegate, NSTextViewDelegate {
    private let reporter = IssueReporter()
    private let scroll = NSTextView.scrollableTextView()
    private let reply = NSTextField()
    private let status = NSTextField(wrappingLabelWithString: "")
    private let send = NSButton(title: "Send", target: nil, action: nil)
    private var sending: Task<Void, Never>?
    private var message: NSTextView { scroll.documentView as! NSTextView }

    init() {
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 520, height: 400), styleMask: [.titled, .closable], backing: .buffered, defer: true)
        super.init(window: window)
        window.title = "Report Issue"
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.contentView = makeContent()
        window.initialFirstResponder = message
        window.center()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    private func makeContent() -> NSView {
        let question = "What went wrong, or what is missing?", address = "Email address, if you want an answer"
        message.delegate = self
        message.isRichText = false
        message.allowsUndo = true
        message.font = .systemFont(ofSize: NSFont.systemFontSize)
        message.textContainerInset = NSSize(width: 2, height: 6)
        message.setAccessibilityLabel(question)
        scroll.borderType = .bezelBorder
        scroll.heightAnchor.constraint(equalToConstant: 140).isActive = true
        reply.setAccessibilityLabel(address)
        reply.contentType = .emailAddress
        let contents = NSTextField(wrappingLabelWithString: "The report has this text, the version of EddaMarkdown "
            + "(\(IssueReporter.version)) and your system (\(IssueReporter.system)). It has nothing from your notes.")
        contents.textColor = .secondaryLabelColor
        send.target = self
        send.action = #selector(sendReport)
        send.keyEquivalent = "\r"
        send.isEnabled = false
        let website = NSButton(title: "Use GitHub Instead", target: self, action: #selector(openWebsite))
        let buttons = NSStackView(views: [website, NSView(), send])

        let stack = NSStackView(views: [
            NSTextField(labelWithString: question), scroll, NSTextField(labelWithString: address), reply, contents, status, buttons,
        ])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.edgeInsets = NSEdgeInsets(top: 20, left: 20, bottom: 20, right: 20)
        for (view, space) in [(scroll, 16), (reply, 16), (contents, 16), (status, 16)] as [(NSView, CGFloat)] {
            stack.setCustomSpacing(space, after: view)
        }
        for view in [scroll, reply, contents, status, buttons] { view.widthAnchor.constraint(equalToConstant: 480).isActive = true }
        return stack
    }

    func textDidChange(_ notification: Notification) { updateButton() }

    private func updateButton() { send.isEnabled = message.isEditable && !trimmed(message.string).isEmpty }

    private func trimmed(_ text: String) -> String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

    @objc private func sendReport() {
        let text = trimmed(message.string)
        guard text.utf16.count <= IssueReporter.longestMessage else {
            show("The text is too long. It has \(text.utf16.count) characters, and \(IssueReporter.longestMessage) are possible.")
            return
        }
        setEditing(false)
        show("Sending…")
        sending = Task {
            do {
                try await reporter.send(text, replyTo: trimmed(reply.stringValue))
                show("Your report has arrived. Thank you!")
            } catch is CancellationError {
                // The window is closed.
            } catch {
                show(error.localizedDescription)
                setEditing(true)
            }
        }
    }

    private func show(_ text: String) {
        status.stringValue = text
        NSAccessibility.post(element: status, notification: .announcementRequested, userInfo: [.announcement: text])
    }

    private func setEditing(_ isEditing: Bool) {
        message.isEditable = isEditing
        reply.isEditable = isEditing
        updateButton()
    }

    @objc private func openWebsite() { NSWorkspace.shared.open(IssueReporter.issues) }

    func windowWillClose(_ notification: Notification) { sending?.cancel() }
}
