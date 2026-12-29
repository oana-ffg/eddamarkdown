import CryptoKit
import Foundation

/// A report did not arrive. The message is for the user.
struct IssueReportFailure: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

/// Sends what the user wrote to the developer, through a service that turns it into an email. It asks for a
/// small calculation first, which keeps spam away without an account.
@MainActor
final class IssueReporter {
    typealias Transport = (URLRequest) async throws -> (Data, URLResponse)

    static let issues = URL(string: "https://github.com/oana-ffg/eddamarkdown/issues")!
    /// The service counts UTF-16 units, too.
    static let longestMessage = 4000
    static let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "development"
    static let system = {
        let version = ProcessInfo.processInfo.operatingSystemVersion
        return "macOS \(version.majorVersion).\(version.minorVersion).\(version.patchVersion)"
    }()
    private static let service = URL(string: "https://issue-intake.firefungames.workers.dev/v1/")!
    /// How long the service recognizes a report that arrives twice.
    private static let memory: TimeInterval = 23 * 3600

    private struct Draft: Equatable { var message, replyTo: String }

    private let transport: Transport
    private var last: Draft?
    private var id = UUID()
    private var started = Date.distantPast
    private var retryAt = Date.distantPast

    init(transport: @escaping Transport = { try await URLSession.shared.data(for: $0) }) { self.transport = transport }

    /// Returns when the report has arrived. Throws an `IssueReportFailure` if it has not, as far as anybody
    /// knows, or a `CancellationError` if the user does not want to wait any longer.
    func send(_ message: String, replyTo: String) async throws {
        guard .now >= retryAt else { throw IssueReportFailure("The service needs a pause. \(tryAgain)") }
        let draft = Draft(message: message, replyTo: replyTo)
        if draft != last || Date.now.timeIntervalSince(started) > Self.memory {
            // Trying the same report again keeps its number, so that it cannot arrive twice.
            (last, id, started) = (draft, UUID(), .now)
        }
        do {
            if try await trySend(draft) { return }
            if try await trySend(draft) { return }
        } catch let error as URLError {
            try Task.checkCancellation()
            throw IssueReportFailure("There is no connection to the service. \(error.localizedDescription)")
        } catch is DecodingError {
            throw IssueReportFailure("The service gave an answer that this version does not understand.")
        }
        throw IssueReportFailure("The service did not accept the report. Try again.")
    }

    /// Returns false if the calculation came too late, which a new one can fix.
    private func trySend(_ draft: Draft) async throws -> Bool {
        let (question, first) = try await transport(URLRequest(url: Self.service.appending(path: "challenge")))
        guard Self.isSuccess(first) else { throw refusal(first, try Self.errorCode(question, first)) }
        let challenge = try JSONDecoder().decode(Challenge.self, from: question)
        let nonce = try await Self.solve(challenge)
        var request = URLRequest(url: Self.service.appending(path: "reports"))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(Report(
            reportId: id.uuidString.lowercased(), challengeToken: challenge.token, challengeNonce: nonce,
            appVersion: Self.version, os: Self.system, message: draft.message,
            replyTo: draft.replyTo.isEmpty ? nil : draft.replyTo))
        let (data, answer) = try await transport(request)
        if Self.isSuccess(answer) { return true }
        let code = try Self.errorCode(data, answer)
        if code == "invalid_challenge" { return false }
        throw refusal(answer, code)
    }

    private static func isSuccess(_ answer: URLResponse) -> Bool { 200..<300 ~= (answer as! HTTPURLResponse).statusCode }

    private static func errorCode(_ data: Data, _ answer: URLResponse) throws -> String? {
        answer.mimeType == "application/json" ? try JSONDecoder().decode(Problem.self, from: data).error : nil
    }

    /// What to tell the user.
    private func refusal(_ answer: URLResponse, _ code: String?) -> IssueReportFailure {
        let answer = answer as! HTTPURLResponse
        if let delay = answer.value(forHTTPHeaderField: "Retry-After").flatMap(TimeInterval.init) {
            retryAt = .now.addingTimeInterval(delay)
        }
        return switch (answer.statusCode, code) {
        case (400, _): .init("The service did not accept the report. Is the email address right?")
        case (_, "duplicate_report"): .init("The same report was sent a short time ago, so this one was not sent.")
        case (_, "rate_limited"): .init("The service got too many reports. \(tryAgain)")
        default: .init("The service could not deliver the report. \(tryAgain)")
        }
    }

    private var tryAgain: String {
        retryAt > .now ? "Try again after \(retryAt.formatted(date: .omitted, time: .shortened))." : "Try again later."
    }

    /// Finds a number for which the hash starts with enough zero bits.
    private nonisolated static func solve(_ challenge: Challenge) async throws -> String {
        for number in 0... {
            try Task.checkCancellation()
            let digest = Array(SHA256.hash(data: Data("\(challenge.token):\(number)".utf8)))
            if (0..<challenge.difficulty).allSatisfy({ digest[$0 / 8] & (0x80 >> UInt8($0 % 8)) == 0 }) { return String(number) }
        }
        fatalError("The numbers do not end")
    }

    private struct Challenge: Decodable {
        var token: String
        var difficulty: Int
    }

    private struct Problem: Decodable { var error: String? }

    private struct Report: Encodable {
        var reportId, challengeToken, challengeNonce: String
        var project = "eddamarkdown"
        var appVersion, os, message: String
        var replyTo: String?
        /// The app has no logs.
        var includeLogs = false
    }
}
