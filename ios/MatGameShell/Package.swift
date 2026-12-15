// swift-tools-version: 5.9
// The iOS app shell of the Mat games (the counterpart of src/MatGame.Shell on Windows): a WKWebView that serves the game's web files from the app,
// speaks the bridge of docs/PROTOCOL.md and keeps storage and secrets on the device. A game app references it by path (../../MatGame/ios/MatGameShell),
// as the Windows apps reference ../MatGame/src/MatGame.Shell.
import PackageDescription

let package = Package(
    name: "MatGameShell",
    platforms: [.iOS(.v17)],
    products: [
        .library(name: "MatGameShell", targets: ["MatGameShell"]),
    ],
    targets: [
        .target(name: "MatGameShell"),
        .testTarget(name: "MatGameShellTests", dependencies: ["MatGameShell"]),
    ]
)
