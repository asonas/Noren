// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "SansakuCore",
    platforms: [.macOS(.v15), .iOS(.v18)],
    products: [.library(name: "KonpeitoAPI", targets: ["KonpeitoAPI"]), .library(name: "ReaderCore", targets: ["ReaderCore"])],
    targets: [
        .target(name: "KonpeitoAPI"),
        .target(name: "ReaderCore", dependencies: ["KonpeitoAPI"]),
        .testTarget(name: "KonpeitoAPITests", dependencies: ["KonpeitoAPI"]),
        .testTarget(name: "KonpeitoTokenStoreTests", dependencies: ["KonpeitoAPI"]),
        .testTarget(name: "ReaderModelTests", dependencies: ["ReaderCore"]),
        .testTarget(name: "KonpeitoContractTests", dependencies: ["KonpeitoAPI"])
    ]
)
