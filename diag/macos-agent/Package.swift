// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "BBTechDiagAgent",
    platforms: [.macOS(.v10_15)],
    products: [.executable(name: "bbtech-diag-agent", targets: ["Agent"])],
    targets: [
        // The report, the hand-over to the website and the parsers: no hardware access, fully testable.
        .target(name: "AgentCore"),
        // Drive SMART logs through Apple's plug-in interfaces, which can only be called from C.
        .target(name: "CSmart", linkerSettings: [.linkedFramework("IOKit"), .linkedFramework("CoreFoundation")]),
        .executableTarget(name: "Agent", dependencies: ["AgentCore", "CSmart"]),
        .testTarget(name: "AgentCoreTests", dependencies: ["AgentCore"]),
    ]
)
