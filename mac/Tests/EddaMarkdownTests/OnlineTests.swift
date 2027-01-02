import CryptoKit
import Sparkle
import XCTest
@testable import EddaMarkdown

@MainActor
final class OnlineTests: XCTestCase {
    /// Answers to reports, in this order. None is a receipt.
    private var answers: [(Data, URLResponse)?] = []
    private var reports: [[String: Any]] = []
    private var challenge = #"{"token":"t0ken","difficulty":10,"expiresAt":"2030-01-01T00:00:00Z"}"#
    private lazy var reporter = IssueReporter { [unowned self] request in try answer(request) }

    private func answer(_ request: URLRequest) throws -> (Data, URLResponse) {
        guard request.httpMethod == "POST" else {
            XCTAssertEqual(request.url!.absoluteString, "https://issue-intake.firefungames.workers.dev/v1/challenge")
            return json(challenge)
        }
        XCTAssertEqual(request.url!.absoluteString, "https://issue-intake.firefungames.workers.dev/v1/reports")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Content-Type"), "application/json")
        reports.append(try JSONSerialization.jsonObject(with: request.httpBody!) as! [String: Any])
        return answers.removeFirst() ?? json(#"{"ok":true,"reportId":"\#(reports.last!["reportId"]!)"}"#, 201)
    }

    private func json(
        _ text: String, _ status: Int = 200, type: String = "application/json", headers: [String: String] = [:]
    ) -> (Data, URLResponse) {
        let headers = headers.merging(["Content-Type": type]) { $1 }
        return (Data(text.utf8), HTTPURLResponse(
            url: URL(string: "https://example.com")!, statusCode: status, httpVersion: nil, headerFields: headers)!)
    }

    private func problem(_ code: String, _ status: Int, headers: [String: String] = [:]) -> (Data, URLResponse) {
        json(#"{"ok":false,"error":"\#(code)"}"#, status, headers: headers)
    }

    private func assertRefused(_ message: String, _ expected: String, line: UInt = #line) async {
        do {
            try await reporter.send(message, replyTo: "")
            XCTFail("The report arrived", line: line)
        } catch {
            XCTAssertTrue(error is IssueReportFailure, "\(error)", line: line)
            XCTAssertTrue(error.localizedDescription.contains(expected), error.localizedDescription, line: line)
        }
    }

    func testReportHasWhatTheServiceNeeds() async throws {
        answers = [nil, nil]
        try await reporter.send("It \"broke\"\n🐈", replyTo: "me@example.com")
        let report = reports[0]
        XCTAssertEqual(report["project"] as? String, "eddamarkdown")
        XCTAssertEqual(report["message"] as? String, "It \"broke\"\n🐈")
        XCTAssertEqual(report["replyTo"] as? String, "me@example.com")
        XCTAssertEqual(report["includeLogs"] as? Bool, false)
        XCTAssertEqual(report["os"] as? String, IssueReporter.system)
        XCTAssertNotNil(UUID(uuidString: report["reportId"] as! String))
        let digest = Array(SHA256.hash(data: Data("t0ken:\(report["challengeNonce"] as! String)".utf8)))
        XCTAssertEqual(digest[0], 0)
        XCTAssertLessThan(digest[1], 64)
        XCTAssertEqual(
            Set(report.keys),
            ["reportId", "challengeToken", "challengeNonce", "project", "appVersion", "os", "message", "replyTo", "includeLogs"])

        try await reporter.send("text", replyTo: "")
        XCTAssertNil(reports[1]["replyTo"])
    }

    func testExpiredCalculationIsRepeatedOnce() async throws {
        answers = [problem("invalid_challenge", 400), nil]
        try await reporter.send("text", replyTo: "")
        XCTAssertEqual(reports.count, 2)
        answers = [problem("invalid_challenge", 400), problem("invalid_challenge", 400)]
        await assertRefused("other text", "did not accept")
        XCTAssertEqual(reports.count, 4)
    }

    func testOnlyTheSameReportKeepsItsNumber() async {
        answers = Array(repeating: problem("service_unavailable", 503), count: 4)
        for message in ["text", "text", "other text", "text"] { await assertRefused(message, "could not deliver") }
        let numbers = reports.map { $0["reportId"] as! String }
        XCTAssertEqual(numbers[0], numbers[1])
        XCTAssertNotEqual(numbers[1], numbers[2])
        XCTAssertEqual(numbers[0], numbers[3])
    }

    func testServiceGetsThePauseItAsksFor() async {
        answers = [problem("rate_limited", 429, headers: ["Retry-After": "300"])]
        await assertRefused("text", "too many reports. Try again after")
        await assertRefused("text", "needs a pause")
        XCTAssertEqual(reports.count, 1)
    }

    func testPauseCountsEvenWithABrokenAnswer() async {
        answers = [json("not JSON", 429, headers: ["Retry-After": "300"])]
        await assertRefused("text", "does not understand")
        await assertRefused("text", "needs a pause")
    }

    func testOnlyAReceiptForThisReportCounts() async {
        for receipt in ["<html>", "null", #"{"ok":true}"#, #"{"ok":true,"reportId":"6d2e5f45-7966-4aae-b65e-0edfad191f7b"}"#] {
            answers = [json(receipt)]
            await assertRefused("text", "does not understand")
        }
    }

    func testImpossibleCalculationsAreRefused() async {
        for impossible in ["null", #"{"token":"t","difficulty":-1}"#, #"{"token":"t","difficulty":25}"#] {
            challenge = impossible
            await assertRefused("text", "does not understand")
        }
        XCTAssertTrue(reports.isEmpty)
    }

    func testProblemsAreExplained() async {
        answers = [
            problem("invalid_report", 400), problem("duplicate_report", 429), problem("delivery_failed", 502),
            problem("report_pending", 409),
            json("<html>", 502, type: "text/html"), json("not JSON", 502),
        ]
        for expected in ["email address", "a short time ago", "Try again later", "still delivering", "could not deliver", "does not understand"] {
            await assertRefused("text", expected)
        }
        reporter = IssueReporter { _ in throw URLError(.notConnectedToInternet) }
        await assertRefused("text", "no connection")
    }

    func testAttachesOwnerBearerTokenOnlyToReportPostAndSurfacesUnauthorized() async throws {
        var seen: [URLRequest] = []
        answers = [nil]
        let authed = IssueReporter(
            transport: { [unowned self] request in
                seen.append(request)
                return try answer(request)
            },
            ownerToken: { .present("edda_owner_token\n") }
        )
        try await authed.send("owner note", replyTo: "")
        XCTAssertEqual(seen.count, 2)
        XCTAssertNil(seen[0].value(forHTTPHeaderField: "Authorization"))
        XCTAssertEqual(seen[1].value(forHTTPHeaderField: "Authorization"), "Bearer edda_owner_token")

        answers = [problem("unauthorized", 401)]
        reporter = IssueReporter(
            transport: { [unowned self] request in try answer(request) },
            ownerToken: { .present("revoked_token") }
        )
        await assertRefused("text", "reporter token was rejected")

        var credFailSeen: [URLRequest] = []
        reporter = IssueReporter(
            transport: { [unowned self] request in
                credFailSeen.append(request)
                return try answer(request)
            },
            ownerToken: { .failed }
        )
        await assertRefused("text", "macOS Keychain")
        XCTAssertEqual(credFailSeen.map(\.httpMethod), ["GET"])
        XCTAssertNil(IssueReporter.validatedToken("bad token"))
    }

    func testClosingTheWindowStopsTheCalculation() async {
        challenge = #"{"token":"t","difficulty":24}"#
        let sending = Task { try await reporter.send("text", replyTo: "") }
        try? await Task.sleep(for: .milliseconds(50))
        sending.cancel()
        let result = await sending.result
        XCTAssertThrowsError(try result.get()) { XCTAssertTrue($0 is CancellationError, "\($0)") }
    }

    /// Set EDDA_SNAPSHOTS to a folder to write pictures of the windows there.
    func testSnapshots() throws {
        guard let folder = ProcessInfo.processInfo.environment["EDDA_SNAPSHOTS"] else { return }
        let settings = SettingsStore(url: URL(filePath: folder).appending(path: "none.json"))
        let settingsWindow = SettingsWindow(settings: settings, updates: Updates(settings: settings) { XCTFail($0) }) {}
        settingsWindow.refresh()
        for (name, controller) in [("settings", settingsWindow), ("report", ReportWindow())] {
            let window = try XCTUnwrap(controller.window), content = try XCTUnwrap(window.contentView?.superview)
            window.appearance = NSAppearance(named: .darkAqua)
            content.layoutSubtreeIfNeeded()
            let bitmap = try XCTUnwrap(content.bitmapImageRepForCachingDisplay(in: content.bounds))
            content.cacheDisplay(in: content.bounds, to: bitmap)
            try XCTUnwrap(bitmap.representation(using: .png, properties: [:])).write(to: URL(filePath: "\(folder)/mac-\(name).png"))
        }
    }

    func testOnlyRealUpdateProblemsAreShown() {
        func isFailure(_ code: SUError, because reason: NSError? = nil) -> Bool {
            // Sparkle wraps the reason twice.
            let inner = reason.map { NSError(domain: SUSparkleErrorDomain, code: Int(code.rawValue), userInfo: [NSUnderlyingErrorKey: $0]) }
            let details = inner.map { [NSUnderlyingErrorKey: $0] }
            return Updates.isFailure(NSError(domain: SUSparkleErrorDomain, code: Int(code.rawValue), userInfo: details))
        }
        let offline = NSError(domain: NSURLErrorDomain, code: NSURLErrorNotConnectedToInternet, userInfo: [
            NSUnderlyingErrorKey: NSError(domain: "kCFErrorDomainCFNetwork", code: -1009),
        ])
        XCTAssertFalse(isFailure(.noUpdateError))
        XCTAssertFalse(isFailure(.downloadError, because: offline))
        XCTAssertFalse(isFailure(.downloadError, because: URLError(.timedOut) as NSError))
        for code in [URLError.cannotCreateFile, .cannotWriteToFile, .downloadDecodingFailedToComplete] {
            XCTAssertTrue(isFailure(.downloadError, because: URLError(code) as NSError))
        }
        XCTAssertTrue(isFailure(.downloadError), "This is what an answer like 404 leads to.")
        XCTAssertTrue(isFailure(.signatureError))
        XCTAssertTrue(isFailure(.validationError))
    }
}
