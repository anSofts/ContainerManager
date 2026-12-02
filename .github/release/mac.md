Native macOS app (SwiftUI) to manage **Docker** and **Apple Container** containers and **Kubernetes** resources through their official command-line tools.

## What's new

- The interface is in English, and in Italian on Macs set to Italian (System Settings → General → Language & Region, or per app).
- Engine messages and errors are translated too.

## Install

1. Download `ContainerManager-…-macos-arm64.zip` and open it: you get `ContainerManager.app`.
2. Move it to **Applications**.
3. On first launch, right-click the app → **Open** → **Open**. The app is not signed with a Developer ID, so macOS asks for confirmation once.

Requirements: macOS 14 or later, Mac with Apple silicon. For Intel Macs, build from source with `native/build.sh`.

## Features

- List, start, stop and restart containers; scale Kubernetes deployments.
- Configuration and streaming logs, with sensitive lines masked.
- Create containers with variables passed through a private file, never on the command line.
- Add containers from image archives or exported file systems (also by dropping them on the window or on the Dock icon).
- Edit Docker containers with a snapshot, a verified copy and a restorable backup.

Details in [native/README.md](https://github.com/anSofts/ContainerManager/blob/main/native/README.md).
