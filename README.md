# ContainerManager

App native per gestire container **Docker** e risorse **Kubernetes**, insieme al motore locale di ciascun sistema. I motori restano esterni: le app usano le CLI ufficiali con argomenti separati e output JSON, senza servizi residenti.

| Piattaforma | Cartella | Tecnologia | Motori |
| --- | --- | --- | --- |
| macOS | [`native/`](native/README.md) | SwiftUI | Docker, Apple Container, Kubernetes |
| Windows | [`windows/`](windows/README.md) | WPF, .NET 9 | Docker, Podman, Kubernetes |
| Linux | [`linux/`](linux/README.md) | GTK4 + libadwaita, .NET 9 | Docker, Podman, Kubernetes |

Le app Windows e Linux condividono la logica in [`core/`](core), testata su entrambi i sistemi.

## Download

Ogni piattaforma ha le sue [release](https://github.com/anSofts/ContainerManager/releases), con versioni indipendenti: tag `mac-v…`, `windows-v…` e `linux-v…`. Pubblicare un tag avvia il workflow [`release`](.github/workflows/release.yaml), che esegue i test, compila e allega i file; la versione del tag deve coincidere con quella dei sorgenti (`native/Info.plist` per macOS, `Directory.Build.props` per Windows e Linux).

## Funzioni

- Elenco, avvio, arresto e riavvio dei container; repliche dei deployment Kubernetes.
- Configurazione (porte, variabili, volumi) e log in streaming con le righe sensibili mascherate.
- Creazione di container con le variabili passate tramite un file temporaneo privato, mai sulla riga di comando.
- Aggiunta di container da archivi di immagine (`docker save`, OCI) e da file system esportati, anche compressi o annidati.
- Modifica dei container Docker con snapshot, copia verificata e backup ripristinabile.

Istruzioni di compilazione e uso nei README di ciascuna app.

## Riconoscimenti

ContainerManager è nato come fork di [Podman Desktop](https://github.com/podman-desktop/podman-desktop) (commit [f7218f1](https://github.com/podman-desktop/podman-desktop/commit/f7218f1e533590a81e4c99b56760cdfa1a674613)), sviluppato dai contributori di Podman Desktop e distribuito con licenza Apache 2.0. Il codice Electron è stato rimosso; parte della logica di dominio delle app native è adattata da Podman Desktop, come indicato negli header dei sorgenti.

## Licenza

[Apache License 2.0](LICENSE).
