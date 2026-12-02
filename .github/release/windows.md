Native Windows app (WPF, Windows 11 Fluent theme) to manage **Docker** and **Podman** containers and **Kubernetes** resources through their official command-line tools.

## What's new

- The interface is in English, and in Italian on systems set to Italian. Set `CONTAINERMANAGER_LANGUAGE=en` or `it` to choose.
- Engine messages and errors are translated too.

## Install

Download the executable for your PC and run it: no installation or administrator rights needed, and .NET is included.

- `ContainerManager-…-windows-x64.exe` for Intel and AMD PCs
- `ContainerManager-…-windows-arm64.exe` for ARM PCs (e.g. Snapdragon)

The executable is not signed: on first launch Windows SmartScreen may show a warning; choose **More info** → **Run anyway**.

Requirements: Windows 10 1809 or later, or Windows 11; Docker Desktop, Podman or kubectl installed.

## Features

- List, start, stop and restart containers; scale Kubernetes deployments.
- Configuration and streaming logs, with sensitive lines masked.
- Create containers with variables in a temporary file whose ACL allows only the current user.
- Add containers from image archives or exported file systems, also by dropping them on the window.
- Edit Docker containers with a restorable backup, through Docker Desktop's local named pipe.

Details in [windows/README.md](https://github.com/anSofts/ContainerManager/blob/main/windows/README.md).
