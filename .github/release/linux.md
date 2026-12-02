Native GNOME app (GTK4 + libadwaita) to manage **Docker** and **Podman** containers and **Kubernetes** resources through their official command-line tools.

## What's new

- The interface is in English, and in Italian on systems set to Italian. Set `CONTAINERMANAGER_LANGUAGE=en` or `it` to choose.
- Engine messages and errors are translated too.

## Install

```sh
tar -xzf ContainerManager-0.2.0-linux-x64.tar.gz      # or -linux-arm64
cd ContainerManager-0.2.0-linux-x64
./install.sh                                          # for the current user, in ~/.local
```

For all users: `sudo PREFIX=/usr/local ./install.sh`. To remove it: `./install.sh --uninstall`.

Requirements: GTK 4.14+ and libadwaita 1.5+ (Ubuntu 24.04, Debian 13, Fedora 40 or later); .NET is included. If libadwaita is missing: `sudo apt install libadwaita-1-0` or `sudo dnf install libadwaita`.

## Features

- List, start, stop and restart containers; scale Kubernetes deployments.
- Configuration and streaming logs, with sensitive lines masked.
- Create containers with variables in a temporary `0600` file, never on the command line.
- Add containers from image archives or exported file systems, also by dropping them on the window or with "Open With".
- Edit Docker containers with a restorable backup, through the local Unix socket.
- Local rootless Podman with no setup, plus the connections from `podman system connection`.

Details in [linux/README.md](https://github.com/anSofts/ContainerManager/blob/main/linux/README.md).
