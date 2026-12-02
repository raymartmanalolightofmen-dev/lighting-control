// swift-tools-version:5.7
import PackageDescription

let package = Package(
    name: "LightingControl",
    platforms: [.macOS(.v13)],
    products: [
        .library(name: "DMXEngine", targets: ["DMXEngine"]),
        .executable(name: "dmx-demo", targets: ["DMXDemo"]),
    ],
    targets: [
        .target(name: "DMXEngine"),
        .executableTarget(name: "DMXDemo", dependencies: ["DMXEngine"]),
        .testTarget(name: "DMXEngineTests", dependencies: ["DMXEngine"]),
    ]
)
