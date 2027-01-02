import CryptoKit
import Foundation
import Security

enum OwnerTokenLookup: Sendable, Equatable {
    case absent
    case present(String)
    case failed
}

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
    typealias OwnerTokenProvider = @Sendable () async -> OwnerTokenLookup

    static let issues = URL(string: "https://github.com/oana-ffg/eddamarkdown/issues")!
    /// The service counts UTF-16 units, too.
    static let longestMessage = 4000
    nonisolated static let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "development"
    static let system = {
        let version = ProcessInfo.processInfo.operatingSystemVersion
        return "macOS \(version.majorVersion).\(version.minorVersion).\(version.patchVersion)"
    }()
    private static let service = URL(string: "https://issue-intake.firefungames.workers.dev/v1/")!
    private static let ownerTokenService = "com.firefungames.issue-intake"
    private static let ownerTokenAccount = "owner-token"
    private static let calculations = 0...24

    private struct Draft: Hashable { var message, replyTo: String }

    private let transport: Transport
    private let ownerToken: OwnerTokenProvider
    private var attempts: [Draft: UUID] = [:]
    private var retryAt = Date.distantPast

    /// For the whole app, because a report that is sent again needs to be recognized.
    static let shared = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.httpCookieStorage = nil
        let session = URLSession(configuration: configuration, delegate: NoRedirects(), delegateQueue: nil)
        return IssueReporter(transport: { try await session.data(for: $0) }, ownerToken: { await IssueReporter.readOwnerToken() })
    }()

    init(transport: @escaping Transport, ownerToken: @escaping OwnerTokenProvider = { .absent }) {
        self.transport = transport
        self.ownerToken = ownerToken
    }

    /// Returns when the report has arrived. Throws an `IssueReportFailure` if it has not, as far as anybody
    /// knows, or a `CancellationError` if the user does not want to wait any longer.
    func send(_ message: String, replyTo: String) async throws {
        guard .now >= retryAt else { throw IssueReportFailure("The service needs a pause. \(tryAgain)") }
        let draft = Draft(message: message, replyTo: replyTo)
        // Trying the same report again keeps its number, so that it cannot arrive twice.
        let id = attempts[draft] ?? UUID()
        attempts[draft] = id
        do {
            // The second time is for a calculation that came too late.
            for _ in 1...2 where try await trySend(draft, id: id) {
                attempts[draft] = nil
                return
            }
        } catch let error as URLError {
            try Task.checkCancellation()
            throw IssueReportFailure("There is no connection to the service. \(error.localizedDescription)")
        } catch is DecodingError {
            throw IssueReportFailure("The service gave an answer that this version does not understand.")
        }
        throw IssueReportFailure("The service did not accept the report. Try again.")
    }

    /// Returns false if the calculation came too late, which a new one can fix.
    private func trySend(_ draft: Draft, id: UUID) async throws -> Bool {
        let (question, first) = try await transport(URLRequest(url: Self.service.appending(path: "challenge")))
        readPause(first)
        guard Self.isSuccess(first) else { throw refusal(first, try Self.errorCode(question, first)) }
        let challenge = try JSONDecoder().decode(Challenge.self, from: question)
        guard Self.calculations ~= challenge.difficulty else {
            throw DecodingError.dataCorrupted(.init(codingPath: [], debugDescription: "The calculation is not possible."))
        }
        let nonce = try await Self.solve(challenge)
        var request = URLRequest(url: Self.service.appending(path: "reports"))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if request.url?.scheme == "https",
           request.url?.host == Self.service.host {
            switch await ownerToken() {
            case .absent:
                break
            case .present(let raw):
                guard let token = Self.validatedToken(raw) else {
                    throw IssueReportFailure("Could not read the local reporter token from macOS Keychain.")
                }
                request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            case .failed:
                throw IssueReportFailure("Could not read the local reporter token from macOS Keychain.")
            }
        }
        request.httpBody = try JSONEncoder().encode(Report(
            reportId: id.uuidString.lowercased(), challengeToken: challenge.token, challengeNonce: nonce,
            appVersion: Self.version, os: Self.system, message: draft.message,
            replyTo: draft.replyTo.isEmpty ? nil : draft.replyTo))
        let (data, answer) = try await transport(request)
        readPause(answer)
        if Self.isSuccess(answer) {
            let receipt = try JSONDecoder().decode(Receipt.self, from: data)
            guard receipt.ok, receipt.reportId == id else {
                throw DecodingError.dataCorrupted(.init(codingPath: [], debugDescription: "The receipt is for something else."))
            }
            return true
        }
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
        switch ((answer as! HTTPURLResponse).statusCode, code) {
        case (400, _): .init("The service did not accept the report. Is the email address right?")
        case (401, _): .init("The local reporter token was rejected by the service.")
        case (_, "duplicate_report"): .init("The same report was sent a short time ago, so this one was not sent.")
        case (_, "rate_limited"): .init("The service got too many reports. \(tryAgain)")
        case (_, "report_pending"): .init("The service is still delivering this report. \(tryAgain)")
        default: .init("The service could not deliver the report. \(tryAgain)")
        }
    }

    private func readPause(_ answer: URLResponse) {
        if let delay = (answer as! HTTPURLResponse).value(forHTTPHeaderField: "Retry-After").flatMap(TimeInterval.init) {
            retryAt = .now.addingTimeInterval(delay)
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

    nonisolated static func validatedToken(_ raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .newlines)
        guard !trimmed.isEmpty,
              trimmed.unicodeScalars.allSatisfy({ $0.value >= 0x21 && $0.value <= 0x7E }) else { return nil }
        return trimmed
    }

    private nonisolated static func readOwnerToken() async -> OwnerTokenLookup {
        await Task.detached(priority: .utility) { readOwnerTokenSync() }.value
    }

    private nonisolated static func readOwnerTokenSync() -> OwnerTokenLookup {
        let existsQuery: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: ownerTokenService,
            kSecAttrAccount as String: ownerTokenAccount,
            kSecReturnAttributes as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var attrOut: CFTypeRef?
        let existsStatus = SecItemCopyMatching(existsQuery as CFDictionary, &attrOut)
        if existsStatus == errSecItemNotFound { return .absent }
        guard existsStatus == errSecSuccess else { return .failed }

        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/security")
        process.arguments = ["find-generic-password", "-s", ownerTokenService, "-a", ownerTokenAccount, "-w"]
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = FileHandle.nullDevice
        let done = DispatchSemaphore(value: 0)
        process.terminationHandler = { _ in done.signal() }
        do { try process.run() } catch { return .failed }
        if done.wait(timeout: .now() + .seconds(3)) == .timedOut {
            process.terminate()
            return .failed
        }
        if process.terminationStatus == 44 { return .absent }
        guard process.terminationStatus == 0,
              let text = String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8),
              let token = validatedToken(text) else {
            return .failed
        }
        return .present(token)
    }

    private struct Challenge: Decodable {
        var token: String
        var difficulty: Int
    }

    private struct Receipt: Decodable {
        var ok: Bool
        var reportId: UUID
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

/// The report is only for the service that the app knows.
private final class NoRedirects: NSObject, URLSessionTaskDelegate {
    func urlSession(
        _ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void
    ) { completionHandler(nil) }
}
