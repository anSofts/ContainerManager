// swift-tools-version: 5.9
import PackageDescription

let package = Package(name: "ContainerManager", platforms: [.macOS(.v14)], targets: [
    .target(name: "ManagerCore"),
    .executableTarget(name: "ContainerManager", dependencies: ["ManagerCore"]),
    .executableTarget(name: "ManagerChecks", dependencies: ["ManagerCore"]),
    .testTarget(name: "ManagerCoreTests", dependencies: ["ManagerCore"])
])
