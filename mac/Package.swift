// swift-tools-version: 6.0
import Foundation
import PackageDescription

let core = ProcessInfo.processInfo.environment["EDDA_CORE_DIR"]
    ?? "\(Context.packageDirectory)/../target/mac/release"

let package = Package(
    name: "EddaMarkdown",
    platforms: [.macOS(.v14)],
    targets: [
        .systemLibrary(name: "CEdda"),
        .executableTarget(
            name: "EddaMarkdown",
            dependencies: ["CEdda"],
            linkerSettings: [.unsafeFlags(["\(core)/libedda_core.a"])]
        ),
        .testTarget(name: "EddaMarkdownTests", dependencies: ["EddaMarkdown"]),
    ],
    swiftLanguageModes: [.v5]
)
