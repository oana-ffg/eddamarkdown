// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "EddaMarkdown",
    platforms: [.macOS(.v14)],
    dependencies: [.package(url: "https://github.com/sparkle-project/Sparkle", exact: "2.8.1")],
    targets: [
        .systemLibrary(name: "CEdda"),
        .executableTarget(
            name: "EddaMarkdown",
            dependencies: ["CEdda", .product(name: "Sparkle", package: "Sparkle")],
            linkerSettings: [.unsafeFlags([
                // build.sh writes this file.
                "\(Context.packageDirectory)/../target/mac/libedda_core.a",
                "-Xlinker", "-rpath", "-Xlinker", "@executable_path/../Frameworks",
            ])]
        ),
        .testTarget(name: "EddaMarkdownTests", dependencies: ["EddaMarkdown"]),
    ],
    swiftLanguageModes: [.v5]
)
