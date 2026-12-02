# ContainerManager

**App desktop native e leggere per gestire Docker, Podman, Apple Container e Kubernetes, su macOS, Windows e Linux.**

[Read in English](README.md)

La maggior parte delle interfacce per container sono grandi app Electron con un proprio servizio in background. ContainerManager fa il contrario: una piccola app nativa per ogni sistema (SwiftUI su macOS, WPF su Windows, GTK4 + libadwaita su Linux) che usa le **CLI ufficiali** già installate (`docker`, `podman`, `container`, `kubectl`). Niente processi residenti, niente diritti di root o di amministratore, e i contesti non vengono mai cambiati alle tue spalle.

| Piattaforma | App | Motori | Download |
| --- | --- | --- | --- |
| macOS 14+ (Apple Silicon) | [`native/`](native/README.md) · SwiftUI | Docker, **Apple Container**, Kubernetes | [Release macOS](https://github.com/anSofts/ContainerManager/releases/tag/mac-v0.2.0) |
| Windows 10 1809+ / 11 (x64, ARM64) | [`windows/`](windows/README.md) · WPF, Fluent | Docker, Podman, Kubernetes | [Release Windows](https://github.com/anSofts/ContainerManager/releases/tag/windows-v0.1.0) |
| Linux con GTK 4.14+ / libadwaita 1.5+ (x64, ARM64) | [`linux/`](linux/README.md) · GTK4 + libadwaita | Docker, Podman, Kubernetes | [Release Linux](https://github.com/anSofts/ContainerManager/releases/tag/linux-v0.1.0) |

| Windows | Linux (GNOME) |
| --- | --- |
| ![ContainerManager su Windows](docs/screenshots/windows-main.png) | ![ContainerManager su Linux](docs/screenshots/linux-main.png) |
| ![Log in streaming su Windows, con un segreto mascherato](docs/screenshots/windows-logs.png) | ![Configurazione di un container su Linux](docs/screenshots/linux-configuration.png) |

**Lingue:** inglese e italiano, scelte in base alla lingua del sistema (Windows e Linux; l'app macOS per ora è in italiano). Con `CONTAINERMANAGER_LANGUAGE=en` o `it` si sceglie in modo esplicito.

## Funzioni

- **Elenco e controllo** di container, pod e deployment Kubernetes: avvio, arresto, riavvio, repliche.
- **Configurazione**: porte pubblicate, nomi delle variabili e mount; **log in streaming** in un buffer di 64 KB, con le righe che sembrano segreti mascherate.
- **Creazione di container** con porte, variabili e volumi. Le porte sono di norma su `127.0.0.1` e quelle occupate vengono rifiutate prima di creare qualsiasi cosa. I valori delle variabili passano tramite un file temporaneo leggibile solo da te, mai sulla riga di comando.
- **Aggiunta di container da file**: archivi di immagine `docker save`/OCI e file system `docker export`, anche `.tar.gz`, `.tar.bz2`, `.tar.xz`, `.zip` o archivi annidati, trascinandoli sulla finestra o aprendoli con l'app.
- **Modifica sicura dei container Docker**: snapshot dello strato scrivibile, copia ferma verificata campo per campo, scambio dei nomi. L'originale resta come backup ripristinabile.
- Funziona con **contesti e cluster remoti**: ogni comando passa `--context`, `--connection` e `--namespace` in modo esplicito.

## Installazione

**macOS**: scarica lo `.zip`, sposta `ContainerManager.app` in Applicazioni e al primo avvio fai clic destro → **Apri** (l'app non è ancora notarizzata).

**Windows**: scarica l'`.exe` per il tuo PC (x64 o ARM64) e avvialo. Non serve installarlo e include .NET. Al primo avvio SmartScreen può chiedere conferma (**Ulteriori informazioni** → **Esegui comunque**).

**Linux**: scarica l'archivio per la tua architettura, poi:

```sh
tar -xzf ContainerManager-0.1.0-linux-x64.tar.gz
cd ContainerManager-0.1.0-linux-x64
./install.sh            # per il tuo utente, in ~/.local
```

Se manca libadwaita: `sudo apt install libadwaita-1-0` oppure `sudo dnf install libadwaita`.

## Compilare dai sorgenti

| App | Requisiti | Comando |
| --- | --- | --- |
| macOS | macOS 14+, Swift 5.9+ (Xcode per i test) | `native/build.sh --test` |
| Windows | .NET SDK 9 | `windows\build.ps1 -Test` |
| Linux | .NET SDK 9, GTK4 e libadwaita per avviarla | `linux/build.sh --test` |

```
native/   app macOS (Swift, SwiftUI) con i suoi test
core/     logica C# condivisa da Windows e Linux, con test xUnit eseguiti su entrambi i sistemi
windows/  app WPF
linux/    app GTK4 + libadwaita e pacchetto (file desktop, AppStream, install.sh)
```

Ogni piattaforma ha le sue [release](https://github.com/anSofts/ContainerManager/releases), con versioni indipendenti: tag `mac-v…`, `windows-v…` e `linux-v…`. Pubblicare un tag avvia il workflow [`release`](.github/workflows/release.yaml), che esegue i test, compila e allega i file; la versione del tag deve coincidere con quella dei sorgenti (`native/Info.plist` per macOS, `Directory.Build.props` per Windows e Linux).

## Contribuire

Segnalazioni e pull request sono benvenute: vedi [CONTRIBUTING.md](CONTRIBUTING.md).

## Riconoscimenti

ContainerManager è nato come fork di [Podman Desktop](https://github.com/podman-desktop/podman-desktop) (commit [f7218f1](https://github.com/podman-desktop/podman-desktop/commit/f7218f1e533590a81e4c99b56760cdfa1a674613)), sviluppato dai contributori di Podman Desktop e distribuito con licenza Apache 2.0. Il codice Electron è stato rimosso; parte della logica di dominio delle app native è adattata da Podman Desktop, come indicato negli header dei sorgenti.

## Licenza

[Apache License 2.0](LICENSE).
