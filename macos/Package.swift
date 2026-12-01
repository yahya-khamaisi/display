// swift-tools-version:5.9
// Unit tests for the logic both versions of Open Display share in spirit: how modes become
// Resolution, Size and Refresh rate, the saved settings, and the built-in display rule.
// The app itself builds from OpenDisplay.xcodeproj; run these with `swift test` in macos/.
import PackageDescription

let package = Package(
    name: "OpenDisplayLogic",
    platforms: [.macOS(.v13)],
    targets: [
        .target(name: "OpenDisplayLogic", path: "OpenDisplay/Logic"),
        .testTarget(name: "OpenDisplayLogicTests", dependencies: ["OpenDisplayLogic"], path: "Tests/OpenDisplayLogicTests")
    ]
)
