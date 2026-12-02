# ContainerManager

**Native, lightweight desktop apps to manage Docker, Podman, Apple Container and Kubernetes — on macOS, Windows and Linux.**

[![Latest releases](https://img.shields.io/github/v/release/anSofts/ContainerManager?label=release)](https://github.com/anSofts/ContainerManager/releases)
[![License: Apache 2.0](https://img.shields.io/badge/license-Apache%202.0-blue.svg)](LICENSE)
[![Windows](https://github.com/anSofts/ContainerManager/actions/workflows/windows-app.yaml/badge.svg)](https://github.com/anSofts/ContainerManager/actions/workflows/windows-app.yaml)
[![Linux](https://github.com/anSofts/ContainerManager/actions/workflows/linux-app.yaml/badge.svg)](https://github.com/anSofts/ContainerManager/actions/workflows/linux-app.yaml)

[Leggi in italiano](README.it.md)

Most container GUIs are large Electron apps with a background service of their own. ContainerManager takes the opposite approach: a small native app for each system — SwiftUI on macOS, WPF on Windows, GTK4 + libadwaita on Linux — that drives the **official CLIs** you already have (`docker`, `podman`, `container`, `kubectl`). Nothing runs in the background, nothing needs root or administrator rights, and your contexts are never changed behind your back.

| Platform | App | Engines | Download |
| --- | --- | --- | --- |
| macOS 14+ (Apple Silicon) | [`native/`](native/README.md) · SwiftUI | Docker, **Apple Container**, Kubernetes | [macOS release](https://github.com/anSofts/ContainerManager/releases/tag/mac-v0.2.0) |
| Windows 10 1809+ / 11 (x64, ARM64) | [`windows/`](windows/README.md) · WPF, Fluent | Docker, Podman, Kubernetes | [Windows release](https://github.com/anSofts/ContainerManager/releases/tag/windows-v0.1.0) |
| Linux with GTK 4.14+ / libadwaita 1.5+ (x64, ARM64) | [`linux/`](linux/README.md) · GTK4 + libadwaita | Docker, Podman, Kubernetes | [Linux release](https://github.com/anSofts/ContainerManager/releases/tag/linux-v0.1.0) |

| Windows | Linux (GNOME) |
| --- | --- |
| ![ContainerManager on Windows](docs/screenshots/windows-main.png) | ![ContainerManager on Linux](docs/screenshots/linux-main.png) |
| ![Following logs on Windows, with a secret masked](docs/screenshots/windows-logs.png) | ![Container configuration on Linux](docs/screenshots/linux-configuration.png) |

**Languages:** English and Italian, chosen from the system language (Windows and Linux; the macOS app is in Italian for now). Set `CONTAINERMANAGER_LANGUAGE=en` or `it` to choose one explicitly.

## Features

- **Browse and control** containers, Kubernetes pods and deployments: start, stop, restart, scale replicas.
- **Inspect** published ports, environment variable names and mounts; **follow logs** in a bounded 64 KB buffer, with lines that look like secrets masked.
- **Create containers** from an image with ports, variables and volumes. Ports default to `127.0.0.1` and occupied ports are refused before anything is created. Variable values go through a temporary file readable only by you — never on a command line where other users could see them.
- **Add containers from files**: `docker save`/OCI image archives and `docker export` file systems, also as `.tar.gz`, `.tar.bz2`, `.tar.xz`, `.zip` or nested archives. Drop the file on the window or open it with the app.
- **Edit Docker containers safely**: the app snapshots the writable layer, creates a stopped copy, verifies it field by field, then swaps the names. The original stays as a restorable backup.
- Works with **remote contexts and clusters**: every command passes `--context`, `--connection` and `--namespace` explicitly.

## Install

**macOS** — download the `.zip`, move `ContainerManager.app` to Applications, then right-click → **Open** the first time (the app is not notarized yet).

**Windows** — download the `.exe` for your PC (x64 or ARM64) and run it. No installation, .NET included. SmartScreen may ask for confirmation the first time (**More info** → **Run anyway**).

**Linux** — download the archive for your architecture, then:

```sh
tar -xzf ContainerManager-0.1.0-linux-x64.tar.gz
cd ContainerManager-0.1.0-linux-x64
./install.sh            # for your user, in ~/.local
```

If libadwaita is missing: `sudo apt install libadwaita-1-0` or `sudo dnf install libadwaita`.

## Build from source

| App | Requirements | Command |
| --- | --- | --- |
| macOS | macOS 14+, Swift 5.9+ (Xcode for tests) | `native/build.sh --test` |
| Windows | .NET SDK 9 | `windows\build.ps1 -Test` |
| Linux | .NET SDK 9, GTK4 and libadwaita to run | `linux/build.sh --test` |

```
native/   macOS app (Swift, SwiftUI) with its own tests
core/     C# domain logic shared by Windows and Linux, with xUnit tests run on both systems
windows/  WPF app
linux/    GTK4 + libadwaita app, packaging (desktop file, AppStream, install.sh)
```

Releases are published per platform by pushing a `mac-v*`, `windows-v*` or `linux-v*` tag; see [`.github/workflows/release.yaml`](.github/workflows/release.yaml).

## Contributing

Issues and pull requests are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).

## Credits

ContainerManager started as a fork of [Podman Desktop](https://github.com/podman-desktop/podman-desktop) (commit [f7218f1](https://github.com/podman-desktop/podman-desktop/commit/f7218f1e533590a81e4c99b56760cdfa1a674613)), developed by the Podman Desktop contributors under the Apache License 2.0. The Electron code has been removed; part of the domain logic of the native apps is adapted from Podman Desktop, as noted in the source headers.

## License

[Apache License 2.0](LICENSE).
